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
using System.Reflection;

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
    public async Task ReloadAfterFailedResolve_DiscardsAStatusReadStartedBeforeTheReload()
    {
        var jobId = Guid.NewGuid();
        var reopened = Status(jobId, AsyncImportJobState.WaitingForResolution, isCompleted: false, Conflict("a"));
        var resolved = Status(jobId, AsyncImportJobState.Completed, isCompleted: true, Conflict("a") with { IsResolved = true });
        var lateResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tracker = CreateTracker(jobId, new StatusHandler(request =>
            request == 1 ? lateResponse.Task : Task.FromResult(JsonStatus(reopened))));

        // Drive the poll's GET directly so we can wait until the old response has been processed.
        var refresh = typeof(CurrencyImportJobTracker).GetMethod("RefreshAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var latePoll = (Task)refresh.Invoke(tracker, null)!;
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