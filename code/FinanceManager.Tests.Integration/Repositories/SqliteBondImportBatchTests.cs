using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Infrastructure.Shared.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class SqliteBondImportBatchTests : IDisposable
{
    private const int _userId = 42;

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _context;
    private readonly BondEntryRepository _repo;

    public SqliteBondImportBatchTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .Options);

        _context.Database.EnsureCreated();
        _context.AddBonds(1, 2);
        _repo = new BondEntryRepository(_context);
        _context.SaveChanges();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task AddBatch_PersistsAllEntries_AndPopulatesGeneratedIds()
    {
        var ct = TestContext.Current.CancellationToken;
        var jan10 = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var jan15 = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        var entry1 = new BondEntry(0, jan10, 500m, bondDetailsId: 1) { UserId = _userId };
        var entry2 = new BondEntry(0, jan15, 300m, bondDetailsId: 1) { UserId = _userId };
        List<BondEntry> batch = [entry1, entry2];

        var added = await _repo.Add(batch, cancellationToken: ct);

        Assert.True(added);
        Assert.True(entry1.EntryId > 0, "entry1.EntryId must be populated with database-generated ID");
        Assert.True(entry2.EntryId > 0, "entry2.EntryId must be populated with database-generated ID");
        Assert.NotEqual(entry1.EntryId, entry2.EntryId);

        var dbEntries = await _context.BondEntries
            .AsNoTracking()
            .Where(e => e.UserId == _userId)
            .OrderBy(e => e.PostingDate)
            .ToListAsync(ct);

        Assert.Equal(2, dbEntries.Count);
        Assert.Equal(entry1.EntryId, dbEntries[0].EntryId);
        Assert.Equal(entry2.EntryId, dbEntries[1].EntryId);
        Assert.Empty(_context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task AddBatch_WithTrackedLabels_ReusesExistingLabelsWithoutDuplicateInserts()
    {
        var ct = TestContext.Current.CancellationToken;
        var existingLabel = new FinancialLabel { Name = "FixedIncome" };
        _context.FinancialLabels.Add(existingLabel);
        await _context.SaveChangesAsync(ct);

        var jan10 = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(0, jan10, 500m, bondDetailsId: 1)
        {
            UserId = _userId,
            Labels = [new FinancialLabel { Id = existingLabel.Id, Name = existingLabel.Name }]
        };

        var added = await _repo.Add([entry], cancellationToken: ct);

        Assert.True(added);
        Assert.Equal(1, await _context.FinancialLabels.CountAsync(ct));

        var loaded = await _context.BondEntries
            .Include(e => e.Labels)
            .FirstOrDefaultAsync(e => e.EntryId == entry.EntryId, ct);

        Assert.NotNull(loaded);
        Assert.Single(loaded.Labels);
        Assert.Equal(existingLabel.Id, loaded.Labels.First().Id);
    }

    [Fact]
    public async Task ServiceImport_WithRelationalPersistence_PreservesReverseDayConflict()
    {
        var ct = TestContext.Current.CancellationToken;

        // Setup service with real repository and mocks for plan limits
        var mockCurrencyEntryRepo = new Mock<ITransactionEntryRepository<CashEntry>>();
        var mockInvestmentRepo = new Mock<IInvestmentTransactionRepository>();
        var mockUserRepo = new Mock<IUserRepository>();

        var user = new User { Login = "TestUser", UserId = _userId, PricingLevel = PricingLevel.Premium, CreationDate = DateTime.UtcNow };
        mockUserRepo.Setup(x => x.GetUser(_userId)).ReturnsAsync(user);

        mockCurrencyEntryRepo.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());
        mockInvestmentRepo.Setup(x => x.GetCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());

        var userPlanVerifier = new UserPlanVerifier(
            mockCurrencyEntryRepo.Object,
            mockInvestmentRepo.Object,
            _repo,
            mockUserRepo.Object);

        var importEntryLimitValidator = new ImportEntryLimitValidator(userPlanVerifier);
        var logger = new Mock<ILogger<BondImportService>>();
        var service = new BondImportService(_repo, importEntryLimitValidator, new EfAtomicOperation(_context), Mock.Of<ICacheInvalidator>(), logger.Object);

        // Seed existing baseline entries on Jan 10 and Jan 20
        var jan10 = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var jan15 = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var jan20 = new DateTime(2025, 1, 20, 0, 0, 0, DateTimeKind.Utc);
        var jan25 = new DateTime(2025, 1, 25, 0, 0, 0, DateTimeKind.Utc);

        const int bondA = 1;
        await _repo.Add(new BondEntry(0, jan10, 1000m, bondA) { UserId = _userId }, cancellationToken: ct);
        await _repo.Add(new BondEntry(0, jan20, 500m, bondA) { UserId = _userId }, cancellationToken: ct);

        // Import dataset:
        // - Jan 25: clean new day -> should be imported
        // - Jan 20: exact match with existing entry -> conflict day, should be skipped
        // - Jan 15: clean new day -> should be imported
        List<BondEntryImport> importEntries =
        [
            new(jan15, 200m, bondA),
            new(jan20, 500m, bondA),
            new(jan25, 300m, bondA)
        ];

        var result = await service.ImportOwnerEntries(_userId, importEntries, ct);

        Assert.Equal(2, result.Imported);
        Assert.Equal(0, result.Failed);
        Assert.Single(result.Conflicts);
        Assert.Equal("Exact match", result.Conflicts[0].Reason);

        // Verify database state: 4 total entries in chronological order
        var entries = await _context.BondEntries
            .AsNoTracking()
            .Where(e => e.UserId == _userId)
            .OrderBy(e => e.PostingDate)
            .ToListAsync(ct);

        Assert.Equal(4, entries.Count);
        Assert.Equal(jan10, entries[0].PostingDate);
        Assert.Equal(1000m, entries[0].ValueChange);

        Assert.Equal(jan15, entries[1].PostingDate);
        Assert.Equal(200m, entries[1].ValueChange);

        Assert.Equal(jan20, entries[2].PostingDate);
        Assert.Equal(500m, entries[2].ValueChange);

        Assert.Equal(jan25, entries[3].PostingDate);
        Assert.Equal(300m, entries[3].ValueChange);
    }

    private ImportEntryLimitValidator PremiumLimitValidator()
    {
        var cash = new Mock<ITransactionEntryRepository<CashEntry>>();
        cash.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<int, int>());
        var investments = new Mock<IInvestmentTransactionRepository>();
        investments.Setup(x => x.GetCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<int, int>());
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetUser(_userId)).ReturnsAsync(new User { Login = "TestUser", UserId = _userId, PricingLevel = PricingLevel.Premium, CreationDate = DateTime.UtcNow });
        return new ImportEntryLimitValidator(new UserPlanVerifier(cash.Object, investments.Object, _repo, users.Object));
    }

    private async Task<BondImportReviewedDay> Reviewed(int bond, CancellationToken ct)
    {
        var day = new DateTime(2025, 1, 20, 0, 0, 0, DateTimeKind.Utc);
        return new(DateOnly.FromDateTime(day), bond, SavedEntriesFingerprint.Of(await _repo.GetByOwner(_userId, bond, day, day.AddDays(1).AddTicks(-1), ct).ToListAsync(ct)));
    }

    [Fact]
    public async Task ServiceReplaceOwnerDays_MakesEachDayAndBondMatchTheFile_KeepingMatchingRowsAndTheirLabels()
    {
        var ct = TestContext.Current.CancellationToken;
        var jan20 = new DateTime(2025, 1, 20, 0, 0, 0, DateTimeKind.Utc);
        var label = new FinancialLabel { Name = "Savings" };
        _context.FinancialLabels.Add(label);
        await _context.SaveChangesAsync(ct);
        _context.ChangeTracker.Clear();
        var present = new BondEntry(0, jan20.AddHours(8), 500m, 1) { UserId = _userId, Description = "present", Labels = [new FinancialLabel { Id = label.Id, Name = label.Name }] };
        await _repo.Add([
            present,
            new BondEntry(0, jan20.AddHours(12), 20m, 1) { UserId = _userId, Description = "not in file" },
            new BondEntry(0, jan20.AddHours(12), 70m, 2) { UserId = _userId, Description = "other bond" },
            new BondEntry(0, jan20.AddHours(12), 90m, 1) { UserId = _userId + 1, Description = "other owner" },
        ], ct);
        var service = new BondImportService(_repo, PremiumLimitValidator(), new EfAtomicOperation(_context), Mock.Of<ICacheInvalidator>(), new Mock<ILogger<BondImportService>>().Object);

        var result = await service.ReplaceOwnerDays(_userId, [new(jan20.AddHours(8), 500m, 1, "from file"), new(jan20.AddHours(9), 5m, 1, "surplus")], [await Reviewed(1, ct)], ct);

        Assert.Equal(1, result.Imported); // only the surplus row is new
        var rows = await _context.BondEntries.AsNoTracking().Include(e => e.Labels)
            .OrderBy(e => e.UserId).ThenBy(e => e.BondDetailsId).ThenBy(e => e.PostingDate).ToListAsync(ct);
        Assert.Equal(["present", "surplus", "other bond", "other owner"], rows.Select(e => e.Description));
        var kept = rows[0];
        Assert.Equal(present.EntryId, kept.EntryId);
        Assert.Equal("Savings", Assert.Single(kept.Labels).Name);
        Assert.Equal(505m, rows.Where(e => e.UserId == _userId && e.BondDetailsId == 1).Sum(e => e.ValueChange)); // the balance matches the file
    }

    [Fact]
    public async Task ServiceReplaceOwnerDays_WhenAnInsertFails_RollsBackTheDeletes()
    {
        var ct = TestContext.Current.CancellationToken;
        var jan20 = new DateTime(2025, 1, 20, 0, 0, 0, DateTimeKind.Utc);
        await _repo.Add([
            new BondEntry(0, jan20.AddHours(8), 500m, 1) { UserId = _userId, Description = "bond 1" },
            new BondEntry(0, jan20.AddHours(8), 70m, 2) { UserId = _userId, Description = "bond 2" },
        ], ct);
        // The real repository, except that inserting a bond 2 row fails after the deletes already ran inside the transaction.
        var failingOnBond2 = new Mock<ITransactionEntryRepository<BondEntry>>();
        failingOnBond2.Setup(x => x.GetByOwner(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns((int user, int bond, DateTime start, DateTime end, CancellationToken token) => _repo.GetByOwner(user, bond, start, end, token));
        failingOnBond2.Setup(x => x.DeleteByOwner(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .Returns((int user, IReadOnlyCollection<long> ids, CancellationToken token) => _repo.DeleteByOwner(user, ids, token));
        failingOnBond2.Setup(x => x.Add(It.IsAny<IEnumerable<BondEntry>>(), It.IsAny<CancellationToken>()))
            .Returns((IEnumerable<BondEntry> entries, CancellationToken token) =>
                entries.Any(e => e.BondDetailsId == 2) ? throw new DbUpdateException("disk full") : _repo.Add(entries, token));
        var cacheInvalidator = new Mock<ICacheInvalidator>();
        var service = new BondImportService(failingOnBond2.Object, PremiumLimitValidator(), new EfAtomicOperation(_context), cacheInvalidator.Object, new Mock<ILogger<BondImportService>>().Object);

        var result = await service.ReplaceOwnerDays(_userId, [new(jan20.AddHours(9), 1m, 1, "new 1"), new(jan20.AddHours(9), 2m, 2, "new 2")], [await Reviewed(1, ct), await Reviewed(2, ct)], ct);

        Assert.Equal(0, result.Imported);
        Assert.Equal(2, result.Failed);
        _context.ChangeTracker.Clear();
        var rows = await _context.BondEntries.AsNoTracking().OrderBy(e => e.BondDetailsId).ToListAsync(ct);
        Assert.Equal(["bond 1", "bond 2"], rows.Select(e => e.Description));
        cacheInvalidator.Verify(x => x.InvalidateUser(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}