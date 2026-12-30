using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.TransactionRules;
using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.Extensions.Logging;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class CashImportServiceTests
{
    private readonly Mock<ITransactionEntryRepository<CashEntry>> _mockAccountEntryRepository;
    private readonly Mock<IInvestmentTransactionRepository> _mockInvestmentTransactionRepository;
    private readonly Mock<ITransactionEntryRepository<BondEntry>> _mockBondEntryRepository;
    private readonly Mock<IUserRepository> _mockUserRepository;
    private readonly UserPlanVerifier _userPlanVerifier;
    private readonly CashImportService _service;

    public CashImportServiceTests()
    {
        _mockAccountEntryRepository = new Mock<ITransactionEntryRepository<CashEntry>>();
        _mockInvestmentTransactionRepository = new Mock<IInvestmentTransactionRepository>();
        _mockBondEntryRepository = new Mock<ITransactionEntryRepository<BondEntry>>();

        _mockUserRepository = new Mock<IUserRepository>();
        var user = new User() { Login = "TestUser", UserId = 1, PricingLevel = PricingLevel.Premium, CreationDate = DateTime.UtcNow };
        _mockUserRepository.Setup(x => x.GetUser(It.IsAny<int>())).ReturnsAsync(user);

        // create a real UserPlanVerifier so its CanAddMoreEntries method can be used in test
        _userPlanVerifier = new UserPlanVerifier(_mockAccountEntryRepository.Object,
            _mockInvestmentTransactionRepository.Object, _mockBondEntryRepository.Object, _mockUserRepository.Object);

        // Default: users have no recorded entries of any type, so plan checks pass unless a test overrides this.
        _mockAccountEntryRepository.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());
        _mockInvestmentTransactionRepository.Setup(x => x.GetCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());
        _mockBondEntryRepository.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());

        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var mockLogger = new Mock<ILogger<CashImportService>>();
        var importEntryLimitValidator = new ImportEntryLimitValidator(_userPlanVerifier);
        _service = new CashImportService(_mockAccountEntryRepository.Object, importEntryLimitValidator, _atomicOperation, mockLogger.Object);
    }

    private const int _owner = 7;
    private const int _currency = 3;

    private readonly PassThroughAtomicOperation _atomicOperation = new();

    private CashImportService OwnerService(Mock<ITransactionRuleService>? rules = null) => new(
        _mockAccountEntryRepository.Object, new ImportEntryLimitValidator(_userPlanVerifier), _atomicOperation,
        new Mock<ILogger<CashImportService>>().Object, rules?.Object);

    private void SetupOwnerRows(params CashEntry[] rows) =>
        _mockAccountEntryRepository.Setup(x => x.GetByOwner(_owner, _currency, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(rows.ToAsyncEnumerable());

    [Fact]
    public async Task ImportOwnerEntries_ProbesTheOwnersPoolOfTheCurrency_StoresUnlinkedRows_AndNeverRecalculates()
    {
        var date = new DateTime(2025, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        SetupOwnerRows();
        List<CashEntry>? added = null;
        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<CashEntry> entries, CancellationToken _) => added = [.. entries]).ReturnsAsync(true);

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [new CurrencyEntryImport(date, -5m, "Shop", "Coffee")], TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported);
        var entry = Assert.Single(added!);
        Assert.Equal(_owner, entry.UserId);
        Assert.Equal(_currency, entry.CurrencyId);
        Assert.Equal(-5m, entry.ValueChange);
        // The whole last UTC day is probed, so rows late in the day are seen.
        _mockAccountEntryRepository.Verify(x => x.GetByOwner(_owner, _currency, date.Date, date.Date.AddDays(1).AddTicks(-1), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ImportOwnerEntries_UnrelatedRowsOnTheSameDay_DoNotBlockTheImport()
    {
        var date = new DateTime(2025, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        SetupOwnerRows(new CashEntry(1, date, 10m) { UserId = _owner, CurrencyId = _currency });

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [new CurrencyEntryImport(date, 5m)], TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public async Task ImportOwnerEntries_ExactMatchCountsAsPresent_OffersTheSurplus_AndTheRowsMissingFromTheFile()
    {
        var date = new DateTime(2025, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        // Two rows already exist for the incoming key; the 99 row is not in the file, so it is offered for removal.
        SetupOwnerRows(
            new CashEntry(1, date, 10m) { UserId = _owner, CurrencyId = _currency },
            new CashEntry(2, date, 10m) { UserId = _owner, CurrencyId = _currency },
            new CashEntry(3, date, 99m) { UserId = _owner, CurrencyId = _currency });
        CurrencyEntryImport[] incoming =
        [
            new(date, 10m, "A", "first"),
            new(date, 10m, "B", "second"),
            new(date, 10m, "C", "third"),
        ];

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, incoming, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.Imported);
        Assert.Equal(2, result.Conflicts.Count(x => x.IsExactMatch));
        var surplus = Assert.Single(result.Conflicts, x => !x.IsExactMatch && x.ImportEntry is not null);
        Assert.Equal("third", surplus.ImportEntry!.Description);
        Assert.Null(surplus.ExistingEntry);
        Assert.Equal(2, surplus.ExistingMatchCount);
        var missingFromFile = Assert.Single(result.Conflicts, x => x.ImportEntry is null);
        Assert.Equal(3, missingFromFile.ExistingEntry!.EntryId);
        Assert.Equal("Existing not found in import", missingFromFile.Reason);
    }

    [Fact]
    public async Task ImportOwnerEntries_UnmatchedRowOnAConflictingDay_HasZeroExistingMatchCount()
    {
        var date = new DateTime(2025, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        SetupOwnerRows(new CashEntry(1, date, 10m) { UserId = _owner, CurrencyId = _currency });
        CurrencyEntryImport[] incoming =
        [
            new(date, 10m, "A", "present"),
            new(date, 5m, "B", "new row on overlapping day"),
        ];

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, incoming, TestContext.Current.CancellationToken);

        var unmatched = Assert.Single(result.Conflicts, x => !x.IsExactMatch);
        Assert.Equal("new row on overlapping day", unmatched.ImportEntry!.Description);
        Assert.Null(unmatched.ExistingEntry);
        Assert.Equal(0, unmatched.ExistingMatchCount);
    }

    [Fact]
    public async Task ImportOwnerEntries_AppliesTheRulesLoadedOnceForTheWholeBatch()
    {
        SetupOwnerRows();
        var rules = new Mock<ITransactionRuleService>();
        rules.Setup(x => x.LoadApplicationAsync(_owner, It.IsAny<CancellationToken>())).ReturnsAsync(new TransactionRuleApplication([], []));
        var date = new DateTime(2025, 3, 4, 10, 0, 0, DateTimeKind.Utc);

        var result = await OwnerService(rules).ImportOwnerEntries(_owner, _currency,
            [new CurrencyEntryImport(date, 1m), new CurrencyEntryImport(date.AddDays(1), 2m), new CurrencyEntryImport(date.AddDays(2), 3m)], TestContext.Current.CancellationToken);

        Assert.Equal(3, result.Imported);
        rules.Verify(x => x.LoadApplicationAsync(_owner, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ImportOwnerEntries_SavesManyDaysTogether_NewestFirst_AndReportsProgressPerBatch()
    {
        SetupOwnerRows();
        List<List<decimal>> batches = [];
        SetupAdd(batch => batches.Add([.. batch.Select(x => x.ValueChange)]));
        List<(int, int, int)> progress = [];

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [.. Enumerable.Range(1, 1_100).Select(DayRow)],
            TestContext.Current.CancellationToken, onProgress: Record(progress));

        Assert.Equal((1_100, 0), (result.Imported, result.Failed));
        Assert.Equal([500, 500, 100], batches.Select(x => x.Count));
        Assert.Equal(Enumerable.Range(1, 1_100).Select(x => (decimal)x).Reverse(), batches.SelectMany(x => x));
        Assert.Equal([(500, 500, 0), (1_000, 1_000, 0), (1_100, 1_100, 0)], progress);
    }

    [Fact]
    public async Task ImportOwnerEntries_ARefusedRowInTheMiddle_FailsAlone()
    {
        SetupOwnerRows();
        List<decimal> saved = [];
        SetupAdd(batch =>
        {
            if (batch.Any(x => x.ValueChange == 37)) throw Rejected("row 37");
            saved.AddRange(batch.Select(x => x.ValueChange));
        });
        List<(int Processed, int Imported, int Failed)> progress = [];

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [.. Enumerable.Range(1, 100).Select(DayRow)],
            TestContext.Current.CancellationToken, onProgress: Record(progress));

        Assert.Equal((99, 1), (result.Imported, result.Failed));
        Assert.Equal($"Could not save the entry with date {DayRow(37).PostingDate} and value change {DayRow(37).ValueChange}: "
            + "the database did not accept its data. Check its description, contractor and amount.", Assert.Single(result.Errors));
        Assert.Equal(Enumerable.Range(1, 100).Where(x => x != 37).Select(x => (decimal)x).Reverse(), saved);
        Assert.Equal((100, 99, 1), progress[^1]);
        Assert.All(progress, x => Assert.Equal(x.Processed, x.Imported + x.Failed));
    }

    [Fact]
    public async Task ImportOwnerEntries_AFailureThatMayHaveSavedTheBatch_IsNotTriedAgain_AndIsReportedOnceAtTheEnd()
    {
        SetupOwnerRows();
        var calls = 0;
        SetupAdd(batch =>
        {
            if (++calls == 1) throw new InvalidOperationException("commit failed");
            if (batch.Any(x => x.ValueChange == 37)) throw Rejected("row 37");
        });

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [.. Enumerable.Range(1, 600).Select(DayRow)], TestContext.Current.CancellationToken);

        Assert.Equal((99, 501), (result.Imported, result.Failed));
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal($"500 entries with dates from {DayRow(101).PostingDate} to {DayRow(600).PostingDate} may have been saved, but this could not be confirmed. "
            + "Import the file again to check: entries already saved with the same date and amount are not added twice.", result.Errors[^1]);
    }

    [Theory]
    [InlineData(1, 100, 3)]
    [InlineData(int.MaxValue, 0, 3)]
    public async Task ImportOwnerEntries_ATemporaryFailure_IsTriedOnceMoreInTwoParts(int failingCalls, int imported, int expectedCalls)
    {
        SetupOwnerRows();
        var calls = 0;
        SetupAdd(_ =>
        {
            if (++calls <= failingCalls) throw Rejected("deadlock", isTemporary: true);
        });

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [.. Enumerable.Range(1, 100).Select(DayRow)], TestContext.Current.CancellationToken);

        Assert.Equal(expectedCalls, calls);
        Assert.Equal((imported, 100 - imported), (result.Imported, result.Failed));
        Assert.All(result.Errors, x => Assert.EndsWith("the database was busy or did not answer in time. Import the file again to add it.", x));
    }

    [Fact]
    public async Task ImportOwnerEntries_WhenTheRepositoryDeclines_NamesEveryEntryDate()
    {
        SetupOwnerRows();
        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [DayRow(1), DayRow(2)], TestContext.Current.CancellationToken);

        Assert.Equal([$"Failed to import entry with date {DayRow(2).PostingDate}.", $"Failed to import entry with date {DayRow(1).PostingDate}."], result.Errors);
    }

    [Fact]
    public async Task ImportOwnerEntries_WhenOneEntryTimesOut_SaysItMayHaveBeenSaved()
    {
        SetupOwnerRows();
        SetupAdd(_ => throw new OperationCanceledException());

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [DayRow(1)], TestContext.Current.CancellationToken);

        Assert.Equal((0, 1), (result.Imported, result.Failed));
        Assert.StartsWith($"The entry with date {DayRow(1).PostingDate} and value change {DayRow(1).ValueChange} may have been saved, but", Assert.Single(result.Errors));
    }

    [Fact]
    public async Task ImportOwnerEntries_CancelledBetweenBatches_ReportsExactlyTheSavedRows()
    {
        SetupOwnerRows();
        using var cancellation = new CancellationTokenSource();
        var saved = 0;
        SetupAdd(batch => saved += batch.Count);
        List<(int, int, int)> progress = [];

        await Assert.ThrowsAsync<OperationCanceledException>(() => OwnerService().ImportOwnerEntries(_owner, _currency,
            [.. Enumerable.Range(1, 1_100).Select(DayRow)], cancellation.Token, onProgress: (processed, imported, failed) =>
            {
                progress.Add((processed, imported, failed));
                cancellation.Cancel();
                return Task.CompletedTask;
            }));

        Assert.Equal(500, saved);
        Assert.Equal((500, 500, 0), Assert.Single(progress));
    }

    [Fact]
    public async Task ImportOwnerEntries_ACancelledSave_IsNeitherSplitNorReported()
    {
        SetupOwnerRows();
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        SetupAdd(_ =>
        {
            calls++;
            cancellation.Cancel();
            throw Rejected("operation cancelled by user");
        });
        List<(int, int, int)> progress = [];

        await Assert.ThrowsAsync<OperationCanceledException>(() => OwnerService().ImportOwnerEntries(
            _owner, _currency, [DayRow(1), DayRow(2)], cancellation.Token, onProgress: Record(progress)));

        Assert.Equal(1, calls);
        Assert.Empty(progress);
    }

    [Fact]
    public async Task ImportOwnerEntries_WithConflictsAndInvalidRowsOnSomeDays_SavesTheOtherDaysTogether()
    {
        SetupOwnerRows(new CashEntry(1, DayRow(2).PostingDate, 2m) { UserId = _owner, CurrencyId = _currency });
        List<List<decimal>> batches = [];
        SetupAdd(batch => batches.Add([.. batch.Select(x => x.ValueChange)]));
        List<ImportConflict> conflicts = [];
        List<(int, int, int)> progress = [];
        var notUtc = new CurrencyEntryImport(DateTime.SpecifyKind(DayRow(4).PostingDate, DateTimeKind.Unspecified), 44m);

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency, [DayRow(1), DayRow(2), DayRow(3), DayRow(4), notUtc],
            TestContext.Current.CancellationToken, found => { conflicts.AddRange(found); return Task.CompletedTask; }, Record(progress));

        Assert.Equal([4m, 3m, 1m], Assert.Single(batches));
        Assert.Equal((3, 1), (result.Imported, result.Failed));
        Assert.Contains("is not UTC", Assert.Single(result.Errors));
        Assert.Equal(2m, Assert.Single(conflicts).ImportEntry!.ValueChange);
        Assert.Equal(result.Conflicts, conflicts);
        Assert.Equal((5, 3, 1), progress[^1]);
    }

    private static CurrencyEntryImport DayRow(int day) => new(new DateTime(2020, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddDays(day), day);

    private static TransactionBatchRejectedException Rejected(string message, bool isTemporary = false) => new(message, isTemporary, new InvalidOperationException());

    private static Func<int, int, int, Task> Record(List<(int, int, int)> progress) => (processed, imported, failed) =>
    {
        progress.Add((processed, imported, failed));
        return Task.CompletedTask;
    };

    private void SetupAdd(Action<List<CashEntry>> add) =>
        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()))
            .Returns((IEnumerable<CashEntry> entries, CancellationToken _) =>
            {
                add([.. entries]);
                return Task.FromResult(true);
            });

    [Fact]
    public async Task ImportOwnerEntries_ExceedingThePlanLimit_Throws()
    {
        _mockUserRepository.Setup(x => x.GetUser(It.IsAny<int>())).ReturnsAsync(new User { Login = "Free", UserId = _owner, PricingLevel = PricingLevel.Free, CreationDate = DateTime.UtcNow });
        _mockAccountEntryRepository.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int> { [_owner] = int.MaxValue / 2 });

        await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerService().ImportOwnerEntries(_owner, _currency,
            [new CurrencyEntryImport(DateTime.UtcNow, 1m)], TestContext.Current.CancellationToken));
    }

    private static readonly DateTime _day = new(2025, 3, 4, 0, 0, 0, DateTimeKind.Utc);

    // The days as the owner reviewed them; SetupDayRows records the rows it sets up.
    private readonly Dictionary<DateOnly, string> _reviewed = [];

    private readonly Dictionary<(int Partition, DateTime Day), CashEntry[]> _savedDays = [];

    private void SetupDayRows(DateTime day, params CashEntry[] rows)
    {
        _reviewed[DateOnly.FromDateTime(day)] = SavedEntriesFingerprint.Of(rows);
        _savedDays[(_currency, day)] = rows;
        _mockAccountEntryRepository.Setup(x => x.GetByOwnerDays(_owner, It.IsAny<IReadOnlyCollection<(int Partition, DateTime Day)>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int _, IReadOnlyCollection<(int Partition, DateTime Day)> keys, CancellationToken _) =>
                [.. keys.SelectMany(key => _savedDays[key])]);
    }

    public static TheoryData<string, CashEntry[]> ChangedDays => new()
    {
        { "added", [new(1, _day.AddHours(8), 10m), new(2, _day.AddHours(20), 7m), new(3, _day.AddHours(21), 1m)] },
        { "amount changed", [new(1, _day.AddHours(8), 10m), new(2, _day.AddHours(20), 8m)] },
        { "time changed", [new(1, _day.AddHours(8), 10m), new(2, _day.AddHours(19), 7m)] },
        { "description changed", [new(1, _day.AddHours(8), 10m), new(2, _day.AddHours(20), 7m) { Description = "edited" }] },
        { "contractor changed", [new(1, _day.AddHours(8), 10m), new(2, _day.AddHours(20), 7m) { ContractorDetails = "edited" }] },
        { "deleted", [new(1, _day.AddHours(8), 10m)] },
        { "deleted and added again", [new(1, _day.AddHours(8), 10m), new(3, _day.AddHours(20), 7m)] },
    };

    [Theory]
    [MemberData(nameof(ChangedDays))]
    public async Task ReplaceOwnerDays_WhenADayChangedSinceTheReview_SavesNothing_AndReturnsItsFreshComparison(string change, CashEntry[] saved)
    {
        var otherDay = _day.AddDays(1);
        SetupDayRows(_day, saved);
        SetupDayRows(otherDay, new CashEntry(9, otherDay.AddHours(8), 1m));
        _reviewed[DateOnly.FromDateTime(_day)] = SavedEntriesFingerprint.Of([new CashEntry(1, _day.AddHours(8), 10m), new CashEntry(2, _day.AddHours(20), 7m)]);
        CurrencyEntryImport[] file = [new(_day.AddHours(8), 10m), new(_day.AddHours(9), 5m), new(otherDay.AddHours(8), 1m), new(otherDay.AddHours(9), 2m)];

        var result = await OwnerService().ReplaceOwnerDays(_owner, _currency, file, _reviewed, TestContext.Current.CancellationToken);

        Assert.False(result.Saved, change);
        Assert.Equal(saved.Select(e => e.EntryId), result.OutdatedDays.Select(c => c.ExistingEntry).OfType<CashEntry>().Select(e => e.EntryId).Order());
        Assert.All(result.OutdatedDays, c => Assert.Equal(_day, c.DateTime.Date)); // the unchanged day is not reviewed again
        VerifyNothingWritten();
    }

    [Fact]
    public async Task ReplaceOwnerDays_WithoutTheReviewOfADay_SavesNothing()
    {
        SetupDayRows(_day, new CashEntry(1, _day.AddHours(8), 10m));

        var result = await OwnerService().ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(9), 5m)], new Dictionary<DateOnly, string>(), TestContext.Current.CancellationToken);

        Assert.False(result.Saved);
        Assert.NotEmpty(result.OutdatedDays);
        VerifyNothingWritten();
    }

    private void VerifyNothingWritten()
    {
        _mockAccountEntryRepository.Verify(x => x.DeleteByOwner(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockAccountEntryRepository.Verify(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReplaceOwnerDays_KeepsMatchingRows_DeletesRowsMissingFromTheFile_AndAddsTheRuleAppliedSurplus_InOneAtomicOperation()
    {
        var rules = new Mock<ITransactionRuleService>();
        rules.Setup(x => x.LoadApplicationAsync(_owner, It.IsAny<CancellationToken>())).ReturnsAsync(new TransactionRuleApplication([], []));
        SetupDayRows(_day, new CashEntry(1, _day.AddHours(8), 10m), new CashEntry(2, _day.AddHours(20), 7m));
        SetupDayRows(_day.AddDays(2));
        List<string> calls = [];
        _mockAccountEntryRepository.Setup(x => x.DeleteByOwner(_owner, It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .Callback((int _, IReadOnlyCollection<long> ids, CancellationToken _) => calls.Add($"delete {string.Join(',', ids)}"))
            .ReturnsAsync(1);
        List<CashEntry> added = [];
        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<CashEntry> entries, CancellationToken _) => { calls.Add("add"); added.AddRange(entries); })
            .ReturnsAsync(true);
        CurrencyEntryImport[] fileRows =
        [
            new(_day.AddHours(8), 10m, "Shop", "paired"),
            new(_day.AddHours(9), 5m, "Shop", "surplus"),
            new(_day.AddDays(2).AddHours(1), 3m, null, "another day"),
        ];

        Assert.True((await OwnerService(rules).ReplaceOwnerDays(_owner, _currency, fileRows, _reviewed, TestContext.Current.CancellationToken)).Saved);

        // Row 1 pairs with "paired" and stays as it is (its labels and description survive); row 2 is not in the file.
        Assert.Equal(1, _atomicOperation.Calls);
        Assert.Equal(["delete 2", "add"], calls);
        Assert.Equal(["surplus", "another day"], added.Select(e => e.Description));
        Assert.All(added, e => Assert.True(e.UserId == _owner && e.CurrencyId == _currency));
        _mockAccountEntryRepository.Verify(x => x.DeleteByOwner(It.Is<int>(user => user != _owner), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
        rules.Verify(x => x.LoadApplicationAsync(_owner, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReplaceOwnerDays_ReadsSavedRowsInsideTheAtomicOperation()
    {
        (int, DateTime)[] selectedDays = [(_currency, _day)];
        CashEntry[] rows = [new CashEntry(1, _day.AddHours(8), 10m)];
        _mockAccountEntryRepository.Setup(x => x.GetByOwnerDays(_owner, It.Is<IReadOnlyCollection<(int, DateTime)>>(keys => keys.SequenceEqual(selectedDays)), It.IsAny<CancellationToken>()))
            .Callback(() => Assert.True(_atomicOperation.IsExecuting))
            .ReturnsAsync([.. rows]);

        var result = await OwnerService().ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), 10m)], _reviewed, TestContext.Current.CancellationToken);

        Assert.True(result.Saved);
        _mockAccountEntryRepository.Verify(x => x.GetByOwnerDays(_owner, It.Is<IReadOnlyCollection<(int, DateTime)>>(keys => keys.SequenceEqual(selectedDays)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReplaceOwnerDays_WhenTheDayAlreadyMatchesTheFile_WritesNothing()
    {
        SetupDayRows(_day, new CashEntry(1, _day.AddHours(8), 10m));

        Assert.True((await OwnerService().ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), 10m, null, "same")], _reviewed, TestContext.Current.CancellationToken)).Saved);

        _mockAccountEntryRepository.Verify(x => x.DeleteByOwner(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockAccountEntryRepository.Verify(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReplaceOwnerDays_ChecksThePlanForTheNetIncreaseOnly()
    {
        _mockUserRepository.Setup(x => x.GetUser(It.IsAny<int>())).ReturnsAsync(new User { Login = "Free", UserId = _owner, PricingLevel = PricingLevel.Free, CreationDate = DateTime.UtcNow });
        _mockAccountEntryRepository.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int> { [_owner] = int.MaxValue / 2 });
        // The owner is over the plan, but replacing two rows with two adds nothing.
        SetupDayRows(_day, new CashEntry(1, _day.AddHours(8), 10m), new CashEntry(2, _day.AddHours(20), 7m));
        CurrencyEntryImport[] sameCount = [new(_day.AddHours(8), 10m), new(_day.AddHours(9), 5m)];

        Assert.True((await OwnerService().ReplaceOwnerDays(_owner, _currency, sameCount, _reviewed, TestContext.Current.CancellationToken)).Saved);
        await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerService().ReplaceOwnerDays(_owner, _currency,
            [.. sameCount, new(_day.AddHours(10), 1m)], _reviewed, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReplaceOwnerDays_ReportsAFailedWrite_AndRejectsNonUtcRowsBeforeWriting()
    {
        SetupDayRows(_day);
        var service = OwnerService();

        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        Assert.False((await service.ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), 4m)], _reviewed, TestContext.Current.CancellationToken)).Saved);

        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("boom"));
        Assert.False((await service.ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), 4m)], _reviewed, TestContext.Current.CancellationToken)).Saved);

        _mockAccountEntryRepository.Invocations.Clear();
        Assert.False((await service.ReplaceOwnerDays(_owner, _currency,
            [new(DateTime.SpecifyKind(_day.AddHours(8), DateTimeKind.Unspecified), 4m)], _reviewed, TestContext.Current.CancellationToken)).Saved);
        _mockAccountEntryRepository.Verify(x => x.DeleteByOwner(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    public static TheoryData<string[], string[], long[], string[]> SameKeyRows => new()
    {
        // saved descriptions, file descriptions, ids deleted, descriptions inserted
        { ["Coffee"], ["Lunch", "Coffee"], [], ["Lunch"] },
        { ["Lunch", "Coffee"], ["Coffee"], [1], [] },
        { ["A", "B", "C"], ["C", "A"], [2], [] },
        { ["edited"], ["original"], [], [] }, // no description matches, so the rows still pair by position
    };

    [Theory]
    [MemberData(nameof(SameKeyRows))]
    public async Task ReplaceOwnerDays_AmongRowsWithTheSameKey_PairsEqualDescriptionsFirst(string[] saved, string[] file, long[] deleted, string[] inserted)
    {
        SetupDayRows(_day, [.. saved.Select((description, i) => new CashEntry(i + 1, _day.AddHours(8), -10m) { Description = description, ContractorDetails = "Shop" })]);
        List<long> deletedIds = [];
        _mockAccountEntryRepository.Setup(x => x.DeleteByOwner(_owner, It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .Callback((int _, IReadOnlyCollection<long> ids, CancellationToken _) => deletedIds.AddRange(ids))
            .ReturnsAsync(1);
        List<CashEntry> added = [];
        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<CashEntry> entries, CancellationToken _) => added.AddRange(entries))
            .ReturnsAsync(true);

        Assert.True((await OwnerService().ReplaceOwnerDays(_owner, _currency,
            [.. file.Select(description => new CurrencyEntryImport(_day.AddHours(8), -10m, "Shop", description))], _reviewed, TestContext.Current.CancellationToken)).Saved);

        Assert.Equal(deleted, deletedIds);
        Assert.Equal(inserted, added.Select(e => e.Description));
    }

    [Theory]
    [MemberData(nameof(SameKeyRows))]
    public async Task ImportOwnerEntries_AmongRowsWithTheSameKey_FlagsTheRowsReplaceOwnerDaysChanges(string[] saved, string[] file, long[] deleted, string[] inserted)
    {
        SetupOwnerRows([.. saved.Select((description, i) => new CashEntry(i + 1, _day.AddHours(8), -10m) { Description = description, ContractorDetails = "Shop" })]);

        var result = await OwnerService().ImportOwnerEntries(_owner, _currency,
            [.. file.Select(description => new CurrencyEntryImport(_day.AddHours(8), -10m, "Shop", description))], TestContext.Current.CancellationToken);

        // The preview pairs like the save, so the rows it offers for removal and insertion are the ones the save changes.
        Assert.Equal(deleted, result.Conflicts.Where(c => c.ImportEntry is null).Select(c => c.ExistingEntry!.EntryId));
        Assert.Equal(inserted, result.Conflicts.Where(c => c.ExistingEntry is null).Select(c => c.ImportEntry!.Description));
    }

    [Fact]
    public async Task ImportOwnerEntries_AndReplaceOwnerDays_PairTheSameRow_WhenTheFileListsSubSecondTimesOutOfOrder()
    {
        // Both file rows share the saved row's second-precision key and neither detail matches, so they pair by position.
        var saved = new CashEntry(1, _day.AddHours(8), -10m) { Description = "Saved", ContractorDetails = "Shop" };
        SetupOwnerRows(saved);
        SetupDayRows(_day, saved);
        CurrencyEntryImport[] file =
        [
            new(_day.AddHours(8).AddMilliseconds(900), -10m, "Shop", "Late"),
            new(_day.AddHours(8).AddMilliseconds(100), -10m, "Shop", "Early"),
        ];
        List<CashEntry> added = [];
        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<CashEntry> entries, CancellationToken _) => added.AddRange(entries))
            .ReturnsAsync(true);

        var preview = await OwnerService().ImportOwnerEntries(_owner, _currency, file, TestContext.Current.CancellationToken);
        Assert.True((await OwnerService().ReplaceOwnerDays(_owner, _currency, file, _reviewed, TestContext.Current.CancellationToken)).Saved);

        var offered = Assert.Single(preview.Conflicts, c => c.ExistingEntry is null);
        Assert.Equal("Late", offered.ImportEntry!.Description);
        Assert.Equal(["Late"], added.Select(e => e.Description));
    }

    [Fact]
    public async Task ReplaceOwnerDays_PairsOnTheContractorToo()
    {
        SetupDayRows(_day, new CashEntry(1, _day.AddHours(8), -10m) { Description = "Card", ContractorDetails = "Bakery" },
            new CashEntry(2, _day.AddHours(8), -10m) { Description = "Card", ContractorDetails = "Shop" });
        List<long> deletedIds = [];
        _mockAccountEntryRepository.Setup(x => x.DeleteByOwner(_owner, It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .Callback((int _, IReadOnlyCollection<long> ids, CancellationToken _) => deletedIds.AddRange(ids))
            .ReturnsAsync(1);

        Assert.True((await OwnerService().ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), -10m, "Shop", "Card")], _reviewed, TestContext.Current.CancellationToken)).Saved);

        Assert.Equal([1L], deletedIds);
    }
}