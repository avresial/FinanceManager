using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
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
    public async Task AfterAFailedDecision_ADayResolvedByAPollIsShownAgain_AndPollingResumes()
    {
        var jobId = Guid.NewGuid();
        var reopened = Status(jobId, AsyncImportJobState.WaitingForResolution, isCompleted: false, Conflict("a"));
        var handler = new StatusHandler(reopened);
        await using var tracker = new CurrencyImportJobTracker(
            new CashTransactionsHttpClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }),
            new TestNavigationManager(), Mock.Of<ILoginService>(), NullLogger<CurrencyImportJobTracker>.Instance)
        { JobId = jobId };
        // A poll during the failing request saw the day resolved and the job finished.
        tracker.Receive(Status(jobId, AsyncImportJobState.Completed, isCompleted: true, Conflict("a") with { IsResolved = true }));
        Assert.True(Assert.Single(tracker.Conflicts).IsResolved);

        await tracker.ReloadAfterFailedResolveAsync();

        Assert.False(Assert.Single(tracker.Conflicts).IsResolved);
        Assert.Equal(AsyncImportJobState.WaitingForResolution, tracker.Status!.Status);
        Assert.Equal(1, handler.Requests);
    }

    private static CurrencyImportJobStatusDto Status(Guid jobId, AsyncImportJobState state, bool isCompleted, params ImportJobConflict[] conflicts) =>
        new(jobId, state, 2, 2, 0, 0, conflicts.Length, conflicts.Count(c => c.IsResolved), [], conflicts, isCompleted);

    private sealed class StatusHandler(CurrencyImportJobStatusDto status) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(status) });
        }
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("http://localhost/", "http://localhost/");
    }

    // An import side keeps the conflict serializable, since its date comes from one of the sides.
    private static ImportJobConflict Conflict(string id) =>
        new(id, new ImportConflict(new CurrencyEntryImport(new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), 5m), null, "test"));
}