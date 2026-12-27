using FinanceManager.Api.Features.Transactions.Cash.Services;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;

namespace FinanceManager.Tests.Unit.Api.Features.Transactions.Cash.Services;

[Collection("Api")]
[Trait("Category", "Unit")]
public class CashImportJobStoreTests
{
    private static readonly DateTime _day = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);

    // One conflicting day: a paired row, an incoming surplus and an owner row the file does not carry.
    private static IReadOnlyList<ImportConflict> DayConflicts(DateTime day) =>
    [
        new(new CurrencyEntryImport(day.AddHours(8), 10m, "Shop", "paired"), new CashEntry(1, day.AddHours(8), 10m), "Exact match"),
        new(new CurrencyEntryImport(day.AddHours(9), 5m, "Shop", "surplus"), null, "Import not found in existing"),
        new(null, new CashEntry(2, day.AddHours(20), 7m), "Existing not found in import"),
    ];

    private static string ConflictOf(CashImportJobStore store, Guid jobId)
    {
        store.TryGetStatus(jobId, 1, out var status);
        return status!.Conflicts.First(conflict => conflict.Conflict.DateTime.Date == _day).ConflictId;
    }

    [Fact]
    public void TryAddDayConflicts_ForADayUnderReview_ReplacesItsComparison_SoADecisionOnTheOldOneIsNotFound()
    {
        var store = new CashImportJobStore();
        var jobId = store.CreateOwnerJob(userId: 1, currencyId: 10, totalEntries: 2);
        store.TryAddDayConflicts(jobId, DayConflicts(_day));
        store.TryAddDayConflicts(jobId, DayConflicts(_day.AddDays(1)));
        store.TryMarkCompleted(jobId, new ImportResult(0, 0, [], []));
        var old = ConflictOf(store, jobId);
        store.TryResolveDay(jobId, 1, old, pickImported: true, out _, out var reviewed);
        store.TryReopenDay(jobId, 1, _day);

        store.TryAddDayConflicts(jobId, [.. DayConflicts(_day), new(null, new CashEntry(3, _day.AddHours(21), 1m), "Existing not found in import")]);

        store.TryGetStatus(jobId, 1, out var status);
        Assert.Equal(AsyncImportJobState.CompletedWithConflicts, status!.Status);
        Assert.Equal(5, status.ConflictCount); // three of the changed day and two of the other
        Assert.False(store.TryResolveDay(jobId, 1, old, pickImported: true, out _, out _));
        Assert.True(store.TryResolveDay(jobId, 1, ConflictOf(store, jobId), pickImported: true, out _, out var fresh));
        Assert.Equal(reviewed!.FileRows, fresh!.FileRows);
        Assert.NotEqual(reviewed.SavedFingerprint, fresh.SavedFingerprint);
    }

    [Fact]
    public void TryAddDayConflicts_AddsOnlyTheActionableConflicts()
    {
        var store = new CashImportJobStore();
        var jobId = store.CreateOwnerJob(userId: 1, currencyId: 10, totalEntries: 2);

        var added = store.TryAddDayConflicts(jobId, DayConflicts(_day));
        store.TryGetStatus(jobId, userId: 1, out var status);

        Assert.Equal(["surplus", null], added.Select(c => c.Conflict.ImportEntry?.Description));
        Assert.All(added, c => Assert.False(c.IsResolved));
        Assert.Equal(AsyncImportJobState.WaitingForResolution, status!.Status);
        Assert.Equal(2, status.ConflictCount);
        Assert.Empty(store.TryAddDayConflicts(Guid.NewGuid(), DayConflicts(_day)));
    }

    [Fact]
    public void TryAddDayConflicts_WithOnlyExactMatches_LeavesNothingToResolve()
    {
        var store = new CashImportJobStore();
        var jobId = store.CreateOwnerJob(userId: 1, currencyId: 10, totalEntries: 1);

        var added = store.TryAddDayConflicts(jobId, [new(new CurrencyEntryImport(_day, 100m), new CashEntry(5, _day, 100m), "Exact match")]);
        store.TryGetStatus(jobId, userId: 1, out var status);

        Assert.Empty(added);
        Assert.Equal(0, status!.ConflictCount);
    }

    [Fact]
    public void TryResolveDay_Imported_ResolvesTheWholeDay_AndReturnsEveryFileRowOfIt()
    {
        var store = new CashImportJobStore();
        var jobId = store.CreateOwnerJob(userId: 1, currencyId: 10, totalEntries: 3);
        store.TryAddDayConflicts(jobId, DayConflicts(_day));
        store.TryAddDayConflicts(jobId, DayConflicts(_day.AddDays(1)));

        Assert.True(store.TryResolveDay(jobId, userId: 1, ConflictOf(store, jobId), pickImported: true, out _, out var replacement));
        store.TryGetStatus(jobId, userId: 1, out var status);

        // The paired row is part of the replacement even though it was never offered for review.
        Assert.Equal(["paired", "surplus"], replacement!.FileRows.Select(row => row.Description));
        Assert.Equal(4, status!.ConflictCount);
        Assert.Equal(2, status.ResolvedConflictCount);
    }

    [Fact]
    public void TryResolveDay_Existing_ResolvesTheDayWithoutAReplacement()
    {
        var store = new CashImportJobStore();
        var jobId = store.CreateOwnerJob(userId: 1, currencyId: 10, totalEntries: 2);
        store.TryAddDayConflicts(jobId, DayConflicts(_day));

        Assert.True(store.TryResolveDay(jobId, userId: 1, ConflictOf(store, jobId), pickImported: false, out var newlyResolved, out var replacement));
        store.TryGetStatus(jobId, userId: 1, out var status);

        Assert.True(newlyResolved);
        Assert.Null(replacement);
        Assert.Equal(2, status!.ResolvedConflictCount);
    }

    [Fact]
    public void TryResolveDay_IsOwnerScoped_RejectsAnUnknownDay_AndARepeatIsANoOp()
    {
        var store = new CashImportJobStore();
        var jobId = store.CreateOwnerJob(userId: 1, currencyId: 10, totalEntries: 2);
        store.TryAddDayConflicts(jobId, DayConflicts(_day));

        Assert.False(store.TryResolveDay(jobId, userId: 2, ConflictOf(store, jobId), pickImported: true, out _, out _));
        Assert.False(store.TryResolveDay(jobId, userId: 1, "unknown", pickImported: true, out _, out _));
        Assert.True(store.TryResolveDay(jobId, userId: 1, ConflictOf(store, jobId), pickImported: true, out var firstResolved, out var first));
        Assert.True(store.TryResolveDay(jobId, userId: 1, ConflictOf(store, jobId), pickImported: true, out var againResolved, out var again));

        Assert.True(firstResolved);
        Assert.NotNull(first);
        Assert.False(againResolved);
        Assert.Null(again);
    }

    [Fact]
    public void TryMarkCompleted_ReportsCompletedWhenAllActionableConflictsAreResolved()
    {
        var store = new CashImportJobStore();
        var jobId = store.CreateOwnerJob(userId: 1, currencyId: 10, totalEntries: 1);
        var conflicts = DayConflicts(_day);
        store.TryAddDayConflicts(jobId, conflicts);
        store.TryResolveDay(jobId, userId: 1, ConflictOf(store, jobId), pickImported: true, out _, out _);

        store.TryMarkCompleted(jobId, new ImportResult(Imported: 0, Failed: 0, Errors: [], Conflicts: [.. conflicts]));
        var found = store.TryGetStatus(jobId, userId: 1, out var status);

        Assert.True(found);
        Assert.Equal(AsyncImportJobState.Completed, status!.Status);
        Assert.True(status.IsCompleted);
        Assert.Equal(0, status.ConflictCount - status.ResolvedConflictCount);
    }

    [Fact]
    public void CreateOwnerJob_StoresTheCurrencyScopeWithoutAnAccount_AndOnlyTheOwnerCanReadIt()
    {
        var store = new CashImportJobStore();
        var owner = store.CreateOwnerJob(userId: 1, currencyId: 3, totalEntries: 1);
        var sameOwnerOtherCurrency = store.CreateOwnerJob(userId: 1, currencyId: 4, totalEntries: 1);

        Assert.True(store.TryGetCurrencyId(owner, 1, out var ownerScope));
        Assert.Equal(3, ownerScope);
        Assert.True(store.TryGetCurrencyId(sameOwnerOtherCurrency, 1, out var otherScope));
        Assert.Equal(4, otherScope);
        Assert.NotEqual(owner, sameOwnerOtherCurrency);
        Assert.False(store.TryGetCurrencyId(owner, 2, out _));
        Assert.False(store.TryGetStatus(owner, 2, out _));
        Assert.False(store.CanAccessJob(owner, 2));
        Assert.False(store.TryGetCurrencyId(Guid.NewGuid(), 1, out _));
    }

    [Fact]
    public void TryResolveDay_OfAnotherJob_IsNotFound()
    {
        var store = new CashImportJobStore();
        var job = store.CreateOwnerJob(userId: 1, currencyId: 3, totalEntries: 1);
        var otherJob = store.CreateOwnerJob(userId: 1, currencyId: 4, totalEntries: 1);
        store.TryAddDayConflicts(job, DayConflicts(_day));

        Assert.False(store.TryResolveDay(otherJob, 1, ConflictOf(store, job), pickImported: true, out _, out _));
        Assert.True(store.TryResolveDay(job, 1, ConflictOf(store, job), pickImported: true, out _, out _));
    }

    [Fact]
    public void TryReopenDay_MakesAFailedDecisionRetryable()
    {
        var store = new CashImportJobStore();
        var job = store.CreateOwnerJob(userId: 1, currencyId: 3, totalEntries: 1);
        store.TryAddDayConflicts(job, DayConflicts(_day));
        store.TryResolveDay(job, 1, ConflictOf(store, job), pickImported: true, out _, out _);

        Assert.False(store.TryReopenDay(job, 2, _day)); // not the owner
        Assert.False(store.TryReopenDay(job, 1, _day.AddDays(1)));
        Assert.True(store.TryReopenDay(job, 1, _day));

        store.TryGetStatus(job, 1, out var status);
        Assert.Equal(0, status!.ResolvedConflictCount);
        Assert.True(store.TryResolveDay(job, 1, ConflictOf(store, job), pickImported: true, out _, out var retried));
        Assert.Equal(2, retried!.FileRows.Count);
    }

    [Theory]
    [InlineData(1, AsyncImportJobState.Completed, AsyncImportJobState.CompletedWithConflicts)] // the worker had read every row
    [InlineData(5, AsyncImportJobState.Running, AsyncImportJobState.WaitingForResolution)] // the worker is still reading
    public void TryReopenDay_MovesAJobThatResolvingFinishedBackToWaitingForDecisions(int totalEntries, AsyncImportJobState resolved, AsyncImportJobState reopened)
    {
        var store = new CashImportJobStore();
        var job = store.CreateOwnerJob(userId: 1, currencyId: 3, totalEntries);
        store.TryAddDayConflicts(job, DayConflicts(_day));
        store.TryUpdateProgress(job, processedEntries: 1, imported: 0, failed: 0);
        store.TryResolveDay(job, 1, ConflictOf(store, job), pickImported: true, out _, out _);
        store.TryGetStatus(job, 1, out var afterResolve);
        Assert.Equal(resolved, afterResolve!.Status);

        Assert.True(store.TryReopenDay(job, 1, _day));

        store.TryGetStatus(job, 1, out var afterReopen);
        Assert.Equal(reopened, afterReopen!.Status);
        Assert.Equal(0, afterReopen.ResolvedConflictCount);
    }
}