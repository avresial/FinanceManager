using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Cash.Services;

[Trait("Category", "Unit")]
public class CurrencyImportJobTrackerTests
{
    [Fact]
    public void MergeConflicts_PreservesResolvedStateAndLiveOnlyConflicts()
    {
        var resolved = Conflict("a") with { IsResolved = true };
        var liveOnly = Conflict("b");
        var incoming = Conflict("a");

        var merged = CurrencyImportJobTracker.MergeConflicts([resolved, liveOnly], [incoming]);

        Assert.Contains(merged, x => x.ConflictId == "a" && x.IsResolved);
        Assert.Contains(merged, x => x.ConflictId == "b");
    }

    [Fact]
    public void MergeConflicts_TakingTheServerResolution_ReopensAConflictTheClientHadResolved()
    {
        var resolved = Conflict("a") with { IsResolved = true };

        var merged = CurrencyImportJobTracker.MergeConflicts([resolved], [Conflict("a")], takeServerResolution: true);

        Assert.False(Assert.Single(merged).IsResolved);
    }

    [Fact]
    public void MergeConflicts_TakingTheServerResolution_DropsAReplacedComparison()
    {
        var merged = CurrencyImportJobTracker.MergeConflicts([Conflict("old"), Conflict("kept")], [Conflict("fresh"), Conflict("kept")], takeServerResolution: true);

        Assert.Equal(["fresh", "kept"], merged.Select(x => x.ConflictId));
    }

    [Fact]
    public async Task AfterAFailedDecision_ADayResolvedByAPollIsShownAgain_AndPollingResumes()
    {
        var jobId = Guid.NewGuid();
        var reopened = Status(jobId, AsyncImportJobState.WaitingForResolution, isCompleted: false, Conflict("a"));
        var polled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tracker = CreateTracker(jobId, new StatusHandler(request =>
        {
            if (request == 2) polled.SetResult();
            return Task.FromResult(JsonStatus(reopened));
        }));
        // A poll during the failing request saw the day resolved and the job finished.
        tracker.Receive(Status(jobId, AsyncImportJobState.Completed, isCompleted: true, Conflict("a") with { IsResolved = true }));
        Assert.True(Assert.Single(tracker.Conflicts).IsResolved);

        await tracker.ReloadAfterFailedResolveAsync();

        Assert.False(Assert.Single(tracker.Conflicts).IsResolved);
        Assert.Equal(AsyncImportJobState.WaitingForResolution, tracker.Status!.Status);
        await polled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Refresh_AnExpiredJobReportsItIsUnavailableAndClearsConflicts()
    {
        var jobId = Guid.NewGuid();
        await using var tracker = CreateTracker(jobId, new StatusHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
        tracker.Receive(Status(jobId, AsyncImportJobState.CompletedWithConflicts, isCompleted: true, Conflict("expired")));

        await tracker.RefreshAsync();

        Assert.True(tracker.JobMissing);
        Assert.False(tracker.StatusUnavailable);
        Assert.Empty(tracker.Conflicts);
        Assert.Contains("no longer available", tracker.Error);
    }

    [Fact]
    public async Task ReloadAfterFailedResolve_DiscardsAStatusReadStartedBeforeTheReload()
    {
        var jobId = Guid.NewGuid();
        var reopened = Status(jobId, AsyncImportJobState.WaitingForResolution, isCompleted: false, Conflict("a"));
        var resolved = Status(jobId, AsyncImportJobState.Completed, isCompleted: true, Conflict("a") with { IsResolved = true });
        var lateResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tracker = CreateTracker(jobId, new StatusHandler(request =>
            request == 1 ? lateResponse.Task : Task.FromResult(JsonStatus(reopened))));

        // Drive the poll's GET directly so we can wait until the old response has been processed.
        var latePoll = tracker.RefreshAsync();
        await tracker.ReloadAfterFailedResolveAsync();
        lateResponse.SetResult(JsonStatus(resolved));
        await latePoll;

        Assert.False(Assert.Single(tracker.Conflicts).IsResolved);
        Assert.Equal(AsyncImportJobState.WaitingForResolution, tracker.Status!.Status);
    }

    [Fact]
    public async Task ReloadAfterFailedResolve_KeepsPollingUntilASuccessfulGetReopensTheDay()
    {
        var jobId = Guid.NewGuid();
        var reopened = Status(jobId, AsyncImportJobState.WaitingForResolution, isCompleted: false, Conflict("a"));
        await using var tracker = CreateTracker(jobId, new StatusHandler(request => Task.FromResult(
            request <= 2 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : JsonStatus(reopened))));
        tracker.Receive(Status(jobId, AsyncImportJobState.Completed, isCompleted: true, Conflict("a") with { IsResolved = true }));
        var reopenedByPoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tracker.Changed += () =>
        {
            if (tracker.Conflicts is [ImportJobConflict { IsResolved: false }])
                reopenedByPoll.TrySetResult();
        };

        await tracker.ReloadAfterFailedResolveAsync();
        await reopenedByPoll.Task.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);

        Assert.Equal(AsyncImportJobState.WaitingForResolution, tracker.Status!.Status);
    }

    [Theory]
    [InlineData(null, "Import completed with 1 failed entry.")]
    [InlineData("Save failed.", "Save failed.")]
    public async Task PendingReload_ReportsErrorsFromTheCompletedStatus(string? serverError, string expected)
    {
        var jobId = Guid.NewGuid();
        var completed = Status(jobId, AsyncImportJobState.Completed, isCompleted: true) with
        {
            Failed = 1,
            Errors = serverError is null ? [] : [serverError]
        };
        await using var tracker = CreateTracker(jobId, new StatusHandler(request => Task.FromResult(
            request == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : JsonStatus(completed))));
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tracker.Changed += () =>
        {
            if (tracker.Status is not null) applied.TrySetResult();
        };

        await tracker.ReloadAfterFailedResolveAsync();
        Assert.True(tracker.StatusUnavailable);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);

        Assert.Equal(expected, tracker.Error);
        Assert.False(tracker.StatusUnavailable);
    }

    [Fact]
    public async Task MarkResolved_DiscardsAnOlderPendingReloadResponse_AndPollingContinues()
    {
        var jobId = Guid.NewGuid();
        var reopened = Status(jobId, AsyncImportJobState.WaitingForResolution, isCompleted: false, Conflict("a"));
        var resolved = Status(jobId, AsyncImportJobState.Completed, isCompleted: true, Conflict("a") with { IsResolved = true });
        var reloadResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tracker = CreateTracker(jobId, new StatusHandler(request =>
            request == 1 ? reloadResponse.Task : Task.FromResult(JsonStatus(resolved))));
        tracker.Receive(reopened);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tracker.Changed += () =>
        {
            if (tracker.Status?.IsCompleted == true)
                completed.TrySetResult();
        };

        var reload = tracker.ReloadAfterFailedResolveAsync();
        tracker.MarkResolved(["a"]);
        reloadResponse.SetResult(JsonStatus(reopened));
        await reload;

        Assert.True(Assert.Single(tracker.Conflicts).IsResolved);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReloadAfterDispose_DoesNotRequestStatus()
    {
        var requests = 0;
        var jobId = Guid.NewGuid();
        var tracker = CreateTracker(jobId, new StatusHandler(_ =>
        {
            requests++;
            return Task.FromResult(JsonStatus(Status(jobId, AsyncImportJobState.Completed, isCompleted: true)));
        }));
        await tracker.DisposeAsync();

        await tracker.ReloadAfterFailedResolveAsync();

        Assert.Equal(0, requests);
    }

    private static CurrencyImportJobTracker CreateTracker(Guid jobId, StatusHandler handler) => new(
        new CashTransactionsHttpClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }),
        new TestNavigationManager(), Mock.Of<ILoginService>(), NullLogger<CurrencyImportJobTracker>.Instance)
    { JobId = jobId };

    private static CurrencyImportJobStatusDto Status(Guid jobId, AsyncImportJobState state, bool isCompleted, params ImportJobConflict[] conflicts) =>
        new(jobId, state, 2, 2, 0, 0, conflicts.Length, conflicts.Count(c => c.IsResolved), [], conflicts, isCompleted);

    private static HttpResponseMessage JsonStatus(CurrencyImportJobStatusDto status) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(status) };

    private sealed class StatusHandler(Func<int, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(Interlocked.Increment(ref _requests));
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("http://localhost/", "http://localhost/");
    }

    // An import side keeps the conflict serializable, since its date comes from one of the sides.
    private static ImportJobConflict Conflict(string id) =>
        new(id, new ImportConflict(new CurrencyEntryImport(new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), 5m), null, "test"));
}