using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class BondImportServiceTests
{
    private readonly Mock<ITransactionEntryRepository<BondEntry>> _mockBondEntryRepository;
    private readonly Mock<ITransactionEntryRepository<CashEntry>> _mockCurrencyEntryRepository;
    private readonly Mock<IInvestmentTransactionRepository> _mockInvestmentTransactionRepository;
    private readonly Mock<IUserRepository> _mockUserRepository;
    private readonly UserPlanVerifier _userPlanVerifier;
    private readonly BondImportService _service;

    public BondImportServiceTests()
    {
        _mockBondEntryRepository = new Mock<ITransactionEntryRepository<BondEntry>>();
        _mockCurrencyEntryRepository = new Mock<ITransactionEntryRepository<CashEntry>>();
        _mockInvestmentTransactionRepository = new Mock<IInvestmentTransactionRepository>();
        _mockUserRepository = new Mock<IUserRepository>();

        var user = new User { Login = "TestUser", UserId = 1, PricingLevel = PricingLevel.Premium, CreationDate = DateTime.UtcNow };
        _mockUserRepository.Setup(x => x.GetUser(It.IsAny<int>())).ReturnsAsync(user);

        _userPlanVerifier = new UserPlanVerifier(
            _mockCurrencyEntryRepository.Object,
            _mockInvestmentTransactionRepository.Object,
            _mockBondEntryRepository.Object,
            _mockUserRepository.Object);

        _mockCurrencyEntryRepository.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());
        _mockBondEntryRepository.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());
        _mockInvestmentTransactionRepository.Setup(x => x.GetCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());

        // Default: return empty list for Get queries with or without cancellation token

        var mockLogger = new Mock<ILogger<BondImportService>>();
        var importEntryLimitValidator = new ImportEntryLimitValidator(_userPlanVerifier);
        _service = new BondImportService(
            _mockBondEntryRepository.Object,
            importEntryLimitValidator,
            _atomicOperation,
            _cacheInvalidator.Object,
            mockLogger.Object);
    }

    private const int _owner = 7;
    private readonly PassThroughAtomicOperation _atomicOperation = new();
    private readonly Mock<ICacheInvalidator> _cacheInvalidator = new();

    // The default mock answers Add with false; owner flows write through the cancellable overload.
    private void SetupAddSucceeds() =>
        _mockBondEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

    // The day of each bond as the owner reviewed it; SetupOwnerRows records the rows it sets up.
    private readonly List<BondImportReviewedDay> _reviewed = [];

    private readonly Dictionary<(int Partition, DateTime Day), BondEntry[]> _savedDays = [];

    private void SetupOwnerRows(int bondDetailsId, params BondEntry[] rows)
    {
        _reviewed.RemoveAll(day => day.BondDetailsId == bondDetailsId);
        _reviewed.Add(new(DateOnly.FromDateTime(_day), bondDetailsId, SavedEntriesFingerprint.Of(rows)));
        _mockBondEntryRepository.Setup(x => x.GetByOwner(_owner, bondDetailsId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(rows.ToAsyncEnumerable());
        _savedDays[(bondDetailsId, _day)] = rows;
        _mockBondEntryRepository.Setup(x => x.GetByOwnerDays(_owner, It.IsAny<IReadOnlyCollection<(int Partition, DateTime Day)>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int _, IReadOnlyCollection<(int Partition, DateTime Day)> keys, CancellationToken _) =>
                [.. keys.SelectMany(key => _savedDays[key])]);
    }

    private static BondEntry OwnerRow(long id, DateTime date, decimal valueChange, int bondDetailsId) =>
        new(id, date, valueChange, bondDetailsId) { UserId = _owner };

    [Fact]
    public async Task ImportOwnerEntries_ProbesEachNamedDefinition_AndStoresOwnerRows()
    {
        var date = new DateTime(2025, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        SetupAddSucceeds();
        SetupOwnerRows(2);
        SetupOwnerRows(3);
        List<BondEntry>? added = null;
        _mockBondEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<BondEntry> entries, CancellationToken _) => (added ??= []).AddRange(entries)).ReturnsAsync(true);

        var result = await _service.ImportOwnerEntries(_owner, [new BondEntryImport(date, 5m, 2, "a"), new BondEntryImport(date, 6m, 3, "b")], TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Imported);
        Assert.All(added!, e => Assert.Equal(_owner, e.UserId));
        Assert.Equal([2, 3], added!.Select(e => e.BondDetailsId).Order());
        _mockBondEntryRepository.Verify(x => x.GetByOwner(_owner, 2, date.Date, date.Date.AddDays(1).AddTicks(-1), It.IsAny<CancellationToken>()), Times.Once);
        _mockBondEntryRepository.Verify(x => x.GetByOwner(_owner, 3, date.Date, date.Date.AddDays(1).AddTicks(-1), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ImportOwnerEntries_ReviewsEachDefinitionOnItsOwn_OffersTheSurplus_AndTheRowsMissingFromTheFile()
    {
        var date = new DateTime(2025, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        SetupAddSucceeds();
        SetupOwnerRows(2, OwnerRow(1, date, 10m, 2), OwnerRow(2, date, 10m, 2), OwnerRow(3, date, 99m, 2));
        SetupOwnerRows(3, OwnerRow(4, date, 1m, 3));
        BondEntryImport[] incoming =
        [
            new(date, 10m, 2, "first"), new(date, 10m, 2, "second"), new(date, 10m, 2, "third"),
            new(date, 5m, 3, "another definition, same day"),
        ];

        var result = await _service.ImportOwnerEntries(_owner, incoming, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported); // bond 3 has no overlap, so a bond 2 review never holds it back
        Assert.Equal(2, result.Conflicts.Count(x => x.IsExactMatch));
        var surplus = Assert.Single(result.Conflicts, x => !x.IsExactMatch && x.ImportEntry is not null);
        Assert.Equal("third", surplus.ImportEntry!.Description);
        Assert.Null(surplus.ExistingEntry);
        Assert.Equal(2, surplus.ExistingMatchCount);
        var missingFromFile = Assert.Single(result.Conflicts, x => x.ImportEntry is null);
        Assert.Equal(3, missingFromFile.ExistingEntry!.EntryId);
        Assert.DoesNotContain(result.Conflicts, x => x.ExistingEntry?.EntryId == 4); // bond 3 had no overlap
        Assert.Contains(result.Conflicts, x => x.IsExactMatch && x.ExistingEntry!.EntryId == 1);
    }

    private static readonly DateTime _day = new(2025, 3, 4, 0, 0, 0, DateTimeKind.Utc);

    public static TheoryData<string, BondEntry[]> ChangedDays => new()
    {
        { "added", [new(1, _day.AddHours(10), 10m, 2), new(2, _day.AddHours(12), 2m, 2), new(3, _day.AddHours(13), 1m, 2)] },
        { "units changed", [new(1, _day.AddHours(10), 10m, 2), new(2, _day.AddHours(12), 3m, 2)] },
        { "time changed", [new(1, _day.AddHours(10), 10m, 2), new(2, _day.AddHours(11), 2m, 2)] },
        { "description changed", [new(1, _day.AddHours(10), 10m, 2), new(2, _day.AddHours(12), 2m, 2) { Description = "edited" }] },
        { "deleted", [new(1, _day.AddHours(10), 10m, 2)] },
        { "deleted and added again", [new(1, _day.AddHours(10), 10m, 2), new(3, _day.AddHours(12), 2m, 2)] },
    };

    [Theory]
    [MemberData(nameof(ChangedDays))]
    public async Task ReplaceOwnerDays_WhenADayChangedSinceTheReview_SavesNothing_AndReturnsItsFreshComparison(string change, BondEntry[] saved)
    {
        SetupOwnerRows(2, OwnerRow(1, _day.AddHours(10), 10m, 2), OwnerRow(2, _day.AddHours(12), 2m, 2));
        SetupOwnerRows(3, OwnerRow(9, _day.AddHours(10), 1m, 3));
        BondImportReviewedDay[] reviewed = [.. _reviewed];
        SetupOwnerRows(2, saved);
        BondEntryImport[] file = [new(_day.AddHours(10), 10m, 2), new(_day.AddHours(11).AddMinutes(1), 4m, 2), new(_day.AddHours(11), 5m, 3)];

        var result = await _service.ReplaceOwnerDays(_owner, file, reviewed, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.Imported);
        Assert.True(result.Conflicts.Count > 0, change);
        Assert.Equal(saved.Select(e => e.EntryId), result.Conflicts.Select(c => c.ExistingEntry).OfType<BondEntry>().Select(e => e.EntryId).Order());
        Assert.Equal(_reviewed.Single(day => day.BondDetailsId == 2), Assert.Single(result.ReviewedDays)); // bond 3 is not reviewed again
        VerifyNothingWritten();

        // The answer is the review of the next attempt.
        SetupAddSucceeds();
        var again = await _service.ReplaceOwnerDays(_owner, file, [.. result.ReviewedDays, .. reviewed.Where(day => day.BondDetailsId == 3)], TestContext.Current.CancellationToken);
        Assert.Equal(2, again.Imported);
    }

    [Fact]
    public async Task ReplaceOwnerDays_WithoutTheReviewOfADay_SavesNothing()
    {
        SetupOwnerRows(2, OwnerRow(1, _day.AddHours(10), 10m, 2));

        var result = await _service.ReplaceOwnerDays(_owner, [new BondEntryImport(_day.AddHours(11), 5m, 2)], [], TestContext.Current.CancellationToken);

        Assert.NotEmpty(result.Conflicts);
        VerifyNothingWritten();
    }

    private void VerifyNothingWritten()
    {
        _mockBondEntryRepository.Verify(x => x.DeleteByOwner(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockBondEntryRepository.Verify(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>()), Times.Never);
        _cacheInvalidator.Verify(x => x.InvalidateUser(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReplaceOwnerDays_KeepsMatchingRows_DeletesRowsMissingFromTheFile_AndAddsTheSurplus_ThenInvalidatesTheCache()
    {
        SetupOwnerRows(2, OwnerRow(1, _day.AddHours(10), 10m, 2), OwnerRow(2, _day.AddHours(12), 2m, 2));
        SetupOwnerRows(3);
        List<string> calls = [];
        _mockBondEntryRepository.Setup(x => x.DeleteByOwner(_owner, It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .Callback((int _, IReadOnlyCollection<long> ids, CancellationToken _) => calls.Add($"delete {string.Join(',', ids)}"))
            .ReturnsAsync(1);
        List<BondEntry> added = [];
        _mockBondEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<BondEntry> entries, CancellationToken _) => { calls.Add("add"); added.AddRange(entries); })
            .ReturnsAsync(true);
        _cacheInvalidator.Setup(x => x.InvalidateUser(_owner, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("invalidate"))
            .Returns(ValueTask.CompletedTask);
        _atomicOperation.Committed = () => calls.Add("commit");

        var result = await _service.ReplaceOwnerDays(_owner,
            [new BondEntryImport(_day.AddHours(10), 10m, 2, "one"), new BondEntryImport(_day.AddHours(10), 10m, 2, "two"), new BondEntryImport(_day.AddHours(11), 4m, 3, "other bond")],
            _reviewed, TestContext.Current.CancellationToken);

        // Row 1 pairs with "one" and stays as it is; row 2 is not in the file; "two" and "other bond" are new.
        Assert.Equal(2, result.Imported);
        Assert.Equal(0, result.Failed);
        Assert.Equal(1, _atomicOperation.Calls);
        Assert.Equal(["delete 2", "add", "commit", "invalidate"], calls); // the cache is invalidated once the change is committed
        Assert.Equal(["two", "other bond"], added.Select(e => e.Description));
        Assert.All(added, e => Assert.Equal(_owner, e.UserId));
        _mockBondEntryRepository.Verify(x => x.DeleteByOwner(It.Is<int>(user => user != _owner), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReplaceOwnerDays_ReadsSavedRowsInsideTheAtomicOperation()
    {
        (int, DateTime)[] selectedDays = [(2, _day)];
        BondEntry[] rows = [OwnerRow(1, _day.AddHours(10), 10m, 2)];
        _mockBondEntryRepository.Setup(x => x.GetByOwnerDays(_owner, It.Is<IReadOnlyCollection<(int, DateTime)>>(keys => keys.SequenceEqual(selectedDays)), It.IsAny<CancellationToken>()))
            .Callback(() => Assert.True(_atomicOperation.IsExecuting))
            .ReturnsAsync([.. rows]);

        var result = await _service.ReplaceOwnerDays(_owner, [new BondEntryImport(_day.AddHours(10), 10m, 2)], _reviewed, TestContext.Current.CancellationToken);

        Assert.Empty(result.Errors);
        _mockBondEntryRepository.Verify(x => x.GetByOwnerDays(_owner, It.Is<IReadOnlyCollection<(int, DateTime)>>(keys => keys.SequenceEqual(selectedDays)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReplaceOwnerDays_WhenTheDayAlreadyMatchesTheFile_WritesNothing()
    {
        SetupOwnerRows(2, OwnerRow(1, _day.AddHours(10), 10m, 2));

        var result = await _service.ReplaceOwnerDays(_owner, [new BondEntryImport(_day.AddHours(10), 10m, 2, "same")], _reviewed, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.Imported);
        _mockBondEntryRepository.Verify(x => x.DeleteByOwner(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
        _cacheInvalidator.Verify(x => x.InvalidateUser(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockBondEntryRepository.Verify(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReplaceOwnerDays_ChecksThePlanForTheNetIncreaseAndBatchesTheWrites()
    {
        SetupOwnerRows(2, OwnerRow(1, _day.AddHours(9), 1m, 2));
        var calls = new List<int>();
        _mockBondEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<BondEntry> entries, CancellationToken _) => calls.Add(entries.Count())).ReturnsAsync(true);

        var result = await _service.ReplaceOwnerDays(_owner, Enumerable.Range(0, 1_200).Select(_ => new BondEntryImport(_day.AddHours(10), 1m, 2)), _reviewed, TestContext.Current.CancellationToken);

        Assert.Equal(1_200, result.Imported);
        Assert.Equal([500, 500, 200], calls);

        _mockUserRepository.Setup(x => x.GetUser(It.IsAny<int>())).ReturnsAsync(new User { Login = "Free", UserId = _owner, PricingLevel = PricingLevel.Free, CreationDate = DateTime.UtcNow });
        _mockBondEntryRepository.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int> { [_owner] = int.MaxValue / 2 });
        // Swapping the one saved row for one new row adds nothing; a second new row does.
        Assert.Equal(1, (await _service.ReplaceOwnerDays(_owner, [new BondEntryImport(_day.AddHours(10), 1m, 2)], _reviewed, TestContext.Current.CancellationToken)).Imported);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.ReplaceOwnerDays(_owner,
            [new BondEntryImport(_day.AddHours(10), 1m, 2), new BondEntryImport(_day.AddHours(11), 1m, 2)], _reviewed, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReplaceOwnerDays_LeavesAPartitionWithANonUtcRowUntouched_AndReportsAFailedWrite()
    {
        SetupOwnerRows(2, OwnerRow(1, _day.AddHours(5), 9m, 2));
        SetupOwnerRows(3);
        SetupAddSucceeds();

        var result = await _service.ReplaceOwnerDays(_owner,
            [new BondEntryImport(_day.AddHours(1), 1m, 2), new BondEntryImport(DateTime.SpecifyKind(_day.AddHours(2), DateTimeKind.Unspecified), 2m, 2), new BondEntryImport(_day.AddHours(1), 3m, 3)],
            _reviewed, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported);
        Assert.Equal(2, result.Failed);
        Assert.Single(result.Errors);
        _mockBondEntryRepository.Verify(x => x.DeleteByOwner(_owner, It.Is<IReadOnlyCollection<long>>(ids => ids.Contains(1L)), It.IsAny<CancellationToken>()), Times.Never);

        _mockBondEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _cacheInvalidator.Invocations.Clear();
        var failed = await _service.ReplaceOwnerDays(_owner, [new BondEntryImport(_day.AddHours(1), 3m, 3)], _reviewed, TestContext.Current.CancellationToken);

        Assert.Equal(0, failed.Imported);
        Assert.Equal(1, failed.Failed);
        Assert.Single(failed.Errors);
        _cacheInvalidator.Verify(x => x.InvalidateUser(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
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
        SetupOwnerRows(2, [.. saved.Select((description, i) => new BondEntry(i + 1, _day.AddHours(10), 10m, 2) { UserId = _owner, Description = description })]);
        List<long> deletedIds = [];
        _mockBondEntryRepository.Setup(x => x.DeleteByOwner(_owner, It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .Callback((int _, IReadOnlyCollection<long> ids, CancellationToken _) => deletedIds.AddRange(ids))
            .ReturnsAsync(1);
        List<BondEntry> added = [];
        _mockBondEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<BondEntry> entries, CancellationToken _) => added.AddRange(entries))
            .ReturnsAsync(true);

        await _service.ReplaceOwnerDays(_owner, [.. file.Select(description => new BondEntryImport(_day.AddHours(10), 10m, 2, description))], _reviewed, TestContext.Current.CancellationToken);

        Assert.Equal(deleted, deletedIds);
        Assert.Equal(inserted, added.Select(e => e.Description));
    }

    [Theory]
    [MemberData(nameof(SameKeyRows))]
    public async Task ImportOwnerEntries_AmongRowsWithTheSameKey_FlagsTheRowsReplaceOwnerDaysChanges(string[] saved, string[] file, long[] deleted, string[] inserted)
    {
        SetupOwnerRows(2, [.. saved.Select((description, i) => new BondEntry(i + 1, _day.AddHours(10), 10m, 2) { UserId = _owner, Description = description })]);

        var result = await _service.ImportOwnerEntries(_owner,
            [.. file.Select(description => new BondEntryImport(_day.AddHours(10), 10m, 2, description))], TestContext.Current.CancellationToken);

        // The preview pairs like the save, so the rows it offers for removal and insertion are the ones the save changes.
        Assert.Equal(deleted, result.Conflicts.Where(c => c.ImportEntry is null).Select(c => c.ExistingEntry!.EntryId));
        Assert.Equal(inserted, result.Conflicts.Where(c => c.ExistingEntry is null).Select(c => c.ImportEntry!.Description));
    }

    [Fact]
    public async Task ImportOwnerEntries_AndReplaceOwnerDays_PairTheSameRow_WhenTheFileListsSubSecondTimesOutOfOrder()
    {
        // Both file rows share the saved row's second-precision key and neither description matches, so they pair by position.
        SetupOwnerRows(2, new BondEntry(1, _day.AddHours(10), 10m, 2) { UserId = _owner, Description = "Saved" });
        BondEntryImport[] file =
        [
            new(_day.AddHours(10).AddMilliseconds(900), 10m, 2, "Late"),
            new(_day.AddHours(10).AddMilliseconds(100), 10m, 2, "Early"),
        ];
        List<BondEntry> added = [];
        _mockBondEntryRepository.Setup(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<BondEntry> entries, CancellationToken _) => added.AddRange(entries))
            .ReturnsAsync(true);

        var preview = await _service.ImportOwnerEntries(_owner, file, TestContext.Current.CancellationToken);
        await _service.ReplaceOwnerDays(_owner, file, _reviewed, TestContext.Current.CancellationToken);

        var offered = Assert.Single(preview.Conflicts, c => c.ExistingEntry is null);
        Assert.Equal("Late", offered.ImportEntry!.Description);
        Assert.Equal(["Late"], added.Select(e => e.Description));
    }
}