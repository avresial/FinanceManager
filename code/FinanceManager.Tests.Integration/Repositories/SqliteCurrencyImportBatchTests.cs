using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Infrastructure.Shared.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class SqliteCurrencyImportBatchTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _context;
    private readonly CashEntryRepository _repo;

    // Ordered SQLite setup requires explicit constructor statements and cannot be expressed with a primary constructor.
    public SqliteCurrencyImportBatchTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connection)
                .Options);

        _context.Database.EnsureCreated();
        _repo = new CashEntryRepository(_context);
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

        var entry1 = new CashEntry(0, jan10, 500m) { UserId = 1 };
        var entry2 = new CashEntry(0, jan15, 300m) { UserId = 1 };

        var added = await _repo.Add([entry2, entry1], cancellationToken: ct);

        Assert.True(added);
        Assert.True(entry1.EntryId > 0);
        Assert.True(entry2.EntryId > 0);
        Assert.NotEqual(entry1.EntryId, entry2.EntryId);

        var dbEntries = await _context.CurrencyEntries
            .AsNoTracking()
            .Where(e => e.UserId == 1)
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
        var existingLabel = new FinancialLabel { Name = "Imported" };
        _context.FinancialLabels.Add(existingLabel);
        await _context.SaveChangesAsync(ct);

        var postingDate = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var entry = new CashEntry(0, postingDate, 500m)
        {
            UserId = 1,
            Labels = [new FinancialLabel { Id = existingLabel.Id, Name = existingLabel.Name }]
        };

        var added = await _repo.Add([entry], cancellationToken: ct);

        Assert.True(added);
        Assert.Equal(1, await _context.FinancialLabels.CountAsync(ct));

        var loaded = await _context.CurrencyEntries
            .Include(e => e.Labels)
            .SingleAsync(e => e.EntryId == entry.EntryId, ct);

        Assert.Single(loaded.Labels);
        Assert.Equal(existingLabel.Id, loaded.Labels.First().Id);
    }

    private const int _owner = 1;
    private const int _currency = 2;
    private static readonly DateTime _jan20 = new(2025, 1, 20, 0, 0, 0, DateTimeKind.Utc);

    private ImportEntryLimitValidator PremiumLimitValidator()
    {
        var bonds = new Mock<ITransactionEntryRepository<BondEntry>>();
        bonds.Setup(x => x.GetEntriesCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<int, int>());
        var investments = new Mock<IInvestmentTransactionRepository>();
        investments.Setup(x => x.GetCountPerUser(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<int, int>());
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetUser(_owner)).ReturnsAsync(new User { Login = "TestUser", UserId = _owner, PricingLevel = PricingLevel.Premium, CreationDate = DateTime.UtcNow });
        return new ImportEntryLimitValidator(new UserPlanVerifier(_repo, investments.Object, bonds.Object, users.Object));
    }

    private CashImportService Service(ITransactionEntryRepository<CashEntry> repository) =>
        new(repository, PremiumLimitValidator(), new EfAtomicOperation(_context), new Mock<ILogger<CashImportService>>().Object);

    private async Task<IReadOnlyDictionary<DateOnly, string>> Reviewed(CancellationToken ct) => new Dictionary<DateOnly, string>
    {
        [DateOnly.FromDateTime(_jan20)] = SavedEntriesFingerprint.Of(await _repo.GetByOwner(_owner, _currency, _jan20, _jan20.AddDays(1).AddTicks(-1), ct).ToListAsync(ct)),
    };

    [Fact]
    public async Task ServiceReplaceOwnerDays_MakesTheDayMatchTheFile_KeepingMatchingRowsAndTheirLabels()
    {
        var ct = TestContext.Current.CancellationToken;
        var label = new FinancialLabel { Name = "Groceries" };
        _context.FinancialLabels.Add(label);
        await _context.SaveChangesAsync(ct);
        _context.ChangeTracker.Clear();
        var present = new CashEntry(0, _jan20.AddHours(8), -10m)
        {
            UserId = _owner,
            CurrencyId = _currency,
            Description = "present",
            Labels = [new FinancialLabel { Id = label.Id, Name = label.Name }]
        };
        await _repo.Add([
            present,
            new CashEntry(0, _jan20.AddHours(12), -20m) { UserId = _owner, CurrencyId = _currency, Description = "not in file" },
            new CashEntry(0, _jan20.AddHours(12), -30m) { UserId = _owner, CurrencyId = _currency + 1, Description = "other currency" },
            new CashEntry(0, _jan20.AddHours(12), -40m) { UserId = _owner + 1, CurrencyId = _currency, Description = "other owner" },
        ], ct);

        Assert.True((await Service(_repo).ReplaceOwnerDays(_owner, _currency,
            [new CurrencyEntryImport(_jan20.AddHours(8), -10m, null, "from file"), new CurrencyEntryImport(_jan20.AddHours(9), -5m, null, "surplus")], await Reviewed(ct), ct)).Saved);

        var rows = await _context.CurrencyEntries.AsNoTracking().Include(e => e.Labels)
            .OrderBy(e => e.UserId).ThenBy(e => e.CurrencyId).ThenBy(e => e.PostingDate).ToListAsync(ct);
        Assert.Equal(["present", "surplus", "other currency", "other owner"], rows.Select(e => e.Description));
        Assert.Equal(present.EntryId, rows[0].EntryId);
        Assert.Equal("Groceries", Assert.Single(rows[0].Labels).Name);
        Assert.Equal(-15m, rows.Where(e => e.UserId == _owner && e.CurrencyId == _currency).Sum(e => e.ValueChange)); // the balance matches the file
    }

    [Fact]
    public async Task ServiceReplaceOwnerDays_WhenAnInsertFails_RollsBackTheDeletes()
    {
        var ct = TestContext.Current.CancellationToken;
        await _repo.Add([
            new CashEntry(0, _jan20.AddHours(8), -10m) { UserId = _owner, CurrencyId = _currency, Description = "kept" },
            new CashEntry(0, _jan20.AddHours(12), -20m) { UserId = _owner, CurrencyId = _currency, Description = "not in file" },
        ], ct);
        // The real repository, except that the insert fails after the delete already ran inside the transaction.
        var failingInsert = new Mock<ITransactionEntryRepository<CashEntry>>();
        failingInsert.Setup(x => x.GetByOwner(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns((int user, int currency, DateTime start, DateTime end, CancellationToken token) => _repo.GetByOwner(user, currency, start, end, token));
        failingInsert.Setup(x => x.DeleteByOwner(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .Returns((int user, IReadOnlyCollection<long> ids, CancellationToken token) => _repo.DeleteByOwner(user, ids, token));
        failingInsert.Setup(x => x.Add(It.IsAny<IEnumerable<CashEntry>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException("disk full"));

        Assert.False((await Service(failingInsert.Object).ReplaceOwnerDays(_owner, _currency,
            [new CurrencyEntryImport(_jan20.AddHours(8), -10m), new CurrencyEntryImport(_jan20.AddHours(9), -5m, null, "surplus")], await Reviewed(ct), ct)).Saved);

        failingInsert.Verify(x => x.DeleteByOwner(_owner, It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Once);
        _context.ChangeTracker.Clear();
        var rows = await _context.CurrencyEntries.AsNoTracking().OrderBy(e => e.PostingDate).ToListAsync(ct);
        Assert.Equal(["kept", "not in file"], rows.Select(e => e.Description));
    }
}