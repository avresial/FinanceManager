using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Cash.Services;

// While a job runs, the server sends each conflict once and progress without the list.
[Trait("Category", "Unit")]
public class CurrencyImportJobTrackerLiveListTests
{
    private static readonly Guid _jobId = Guid.NewGuid();
    private static readonly ImportJobConflict[] _all = [.. Enumerable.Range(1, 5).Select(Conflict)];

    [Theory]
    [InlineData(AsyncImportJobState.CompletedWithConflicts)]
    [InlineData(AsyncImportJobState.Failed)]
    public async Task DuplicatedAndUnorderedConflicts_EndAsTheServersList(AsyncImportJobState end)
    {
        await using var tracker = CreateTracker();
        foreach (var index in new[] { 2, 0, 2, 4, 1, 0, 3 })
        {
            tracker.ReceiveConflict(_all[index]);
            tracker.Receive(Progress(index));
        }

        Assert.Equal(_all.Length, tracker.Conflicts.Count);

        tracker.Receive(Full(end, _all));

        Assert.Equal(_all, tracker.Conflicts);
        Assert.Equal(end, tracker.Status!.Status);
    }

    // Joining late, or reconnecting: conflicts sent in between never arrive on their own.
    [Fact]
    public async Task MissedConflicts_ComeWithTheNextFullStatus()
    {
        await using var tracker = CreateTracker();
        tracker.ReceiveConflict(_all[0]);
        tracker.ReceiveConflict(_all[3]);
        tracker.Receive(Progress(4));
        tracker.ReceiveConflict(_all[4]);

        Assert.Equal([_all[0], _all[3], _all[4]], tracker.Conflicts);

        tracker.Receive(Full(AsyncImportJobState.CompletedWithConflicts, _all));
        tracker.ReceiveConflict(_all[1]);

        Assert.Equal(_all, tracker.Conflicts);
    }

    [Fact]
    public async Task ProgressWithoutTheList_KeepsAListReadOverHttp()
    {
        await using var tracker = CreateTracker();
        tracker.Receive(Full(AsyncImportJobState.WaitingForResolution, _all[..3]));

        tracker.Receive(Progress(4));

        Assert.Equal(_all[..3], tracker.Conflicts);
        Assert.Equal(4, tracker.Status!.ProcessedEntries);
    }

    private static CurrencyImportJobTracker CreateTracker() => new(
        new CashTransactionsHttpClient(new HttpClient()), Mock.Of<NavigationManager>(), Mock.Of<ILoginService>(),
        NullLogger<CurrencyImportJobTracker>.Instance)
    { JobId = _jobId };

    private static CurrencyImportJobStatusDto Progress(int processed) =>
        new(_jobId, AsyncImportJobState.WaitingForResolution, 5, processed, 0, 0, processed, 0, [], [], false);

    private static CurrencyImportJobStatusDto Full(AsyncImportJobState state, ImportJobConflict[] conflicts) =>
        new(_jobId, state, 5, state == AsyncImportJobState.WaitingForResolution ? conflicts.Length : 5, 0, 0, conflicts.Length, 0, [], conflicts,
            state != AsyncImportJobState.WaitingForResolution);

    private static ImportJobConflict Conflict(int number) =>
        new($"c{number}", new ImportConflict(new CurrencyEntryImport(new DateTime(2026, 3, number, 0, 0, 0, DateTimeKind.Utc), 5m), null, "test"));
}