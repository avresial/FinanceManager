using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.TransactionRules;
using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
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
    public async Task ImportOwnerEntries_ExceedingThePlanLimit_Throws()
    {
        _mockUserRepository.Setup(x => x.GetUser(It.IsAny<int>())).ReturnsAsync(new User { Login = "Free", UserId = _owner, PricingLevel = PricingLevel.Free, CreationDate = DateTime.UtcNow });
        _mockAccountEntryRepository.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int> { [_owner] = int.MaxValue / 2 });

        await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerService().ImportOwnerEntries(_owner, _currency,
            [new CurrencyEntryImport(DateTime.UtcNow, 1m)], TestContext.Current.CancellationToken));
    }

    private static readonly DateTime _day = new(2025, 3, 4, 0, 0, 0, DateTimeKind.Utc);

    private void SetupDayRows(DateTime day, params CashEntry[] rows) =>
        _mockAccountEntryRepository.Setup(x => x.GetByOwner(_owner, _currency, day, day.AddDays(1).AddTicks(-1), It.IsAny<CancellationToken>()))
            .Returns(() => rows.ToAsyncEnumerable());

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

        Assert.True(await OwnerService(rules).ReplaceOwnerDays(_owner, _currency, fileRows, TestContext.Current.CancellationToken));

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
        CashEntry[] rows = [new CashEntry(1, _day.AddHours(8), 10m)];
        _mockAccountEntryRepository.Setup(x => x.GetByOwner(_owner, _currency, _day, _day.AddDays(1).AddTicks(-1), It.IsAny<CancellationToken>()))
            .Callback(() => Assert.True(_atomicOperation.IsExecuting))
            .Returns(() => rows.ToAsyncEnumerable().Select(row =>
            {
                Assert.True(_atomicOperation.IsExecuting);
                return row;
            }));

        var result = await OwnerService().ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), 10m)], TestContext.Current.CancellationToken);

        Assert.True(result);
        _mockAccountEntryRepository.Verify(x => x.GetByOwner(_owner, _currency, _day, _day.AddDays(1).AddTicks(-1), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReplaceOwnerDays_WhenTheDayAlreadyMatchesTheFile_WritesNothing()
    {
        SetupDayRows(_day, new CashEntry(1, _day.AddHours(8), 10m));

        Assert.True(await OwnerService().ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), 10m, null, "same")], TestContext.Current.CancellationToken));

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

        Assert.True(await OwnerService().ReplaceOwnerDays(_owner, _currency, sameCount, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerService().ReplaceOwnerDays(_owner, _currency,
            [.. sameCount, new(_day.AddHours(10), 1m)], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReplaceOwnerDays_ReportsAFailedWrite_AndRejectsNonUtcRowsBeforeWriting()
    {
        SetupDayRows(_day);
        var service = OwnerService();

        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        Assert.False(await service.ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), 4m)], TestContext.Current.CancellationToken));

        _mockAccountEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("boom"));
        Assert.False(await service.ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), 4m)], TestContext.Current.CancellationToken));

        _mockAccountEntryRepository.Invocations.Clear();
        Assert.False(await service.ReplaceOwnerDays(_owner, _currency,
            [new(DateTime.SpecifyKind(_day.AddHours(8), DateTimeKind.Unspecified), 4m)], TestContext.Current.CancellationToken));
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

        Assert.True(await OwnerService().ReplaceOwnerDays(_owner, _currency,
            [.. file.Select(description => new CurrencyEntryImport(_day.AddHours(8), -10m, "Shop", description))], TestContext.Current.CancellationToken));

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
        SetupOwnerRows(new CashEntry(1, _day.AddHours(8), -10m) { Description = "Saved", ContractorDetails = "Shop" });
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
        Assert.True(await OwnerService().ReplaceOwnerDays(_owner, _currency, file, TestContext.Current.CancellationToken));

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

        Assert.True(await OwnerService().ReplaceOwnerDays(_owner, _currency, [new(_day.AddHours(8), -10m, "Shop", "Card")], TestContext.Current.CancellationToken));

        Assert.Equal([1L], deletedIds);
    }
}