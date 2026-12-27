using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Infrastructure.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Runtime.CompilerServices;
using Xunit;
using Database = FinanceManager.Tests.Integration.Features.Labels.Changes.LabelRenameTests.Database;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// Another request writes after a reviewed import has checked the saved entries and before it writes. PostgreSQL lets the other
/// request finish and then refuses the import's write. SQL Server makes one of the two wait and, when both want the same row, ends
/// one of them. Either way the import is refused or the other request's own user is told that it failed.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ConcurrentImportSaveTests
{
    private const int _bondId = 1;
    private static readonly DateTime _day = new(2025, 1, 20, 0, 0, 0, DateTimeKind.Utc);
    private static readonly CurrencyEntryImport[] _file = [new(_day.AddHours(8), 10m, null, "in both"), new(_day.AddHours(9), 5m, null, "surplus")];
    private static readonly BondEntryImport[] _bondFile = [new(_day.AddHours(8), 10m, _bondId, "in both"), new(_day.AddHours(9), 5m, _bondId, "surplus")];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task AChangeBetweenTheCheckAndTheSave_IsNeverLost(string provider)
    {
        await using var database = await Database.Create(provider, Ct);
        var refuses = provider == "PostgreSql";

        await AnEditedEntry_IsNotRemoved(database, refuses);
        await ADeletedEntry_RefusesTheSave(database, refuses);
        await AnEditedBondEntry_IsNotRemoved(database, refuses);
        await AnAddedEntry_Stays(database);
        await TheSameChoicesAtOnce_AreSavedOnce(database);
        if (provider == "SqlServer")
            await TheConnection_GetsItsUsualIsolationLevelBack(database);
    }

    private static async Task AnEditedEntry_IsNotRemoved(Database database, bool refuses)
    {
        var reviewed = await Seed(database, "in both", "reviewed");
        var (result, editError) = await SaveCashWhile(database, reviewed, async context =>
        {
            (await context.CurrencyEntries.SingleAsync(entry => entry.Description == "reviewed", Ct)).Description = "edited";
            await context.SaveChangesAsync(Ct);
        });

        AssertOnlyOneSucceeded(result.Saved, editError, refuses);
        Assert.Equal(result.Saved ? ["in both", "surplus"] : ["edited", "in both"], await Stored(database));
        Assert.Equal(!result.Saved, result.OutdatedDays.Any(conflict => conflict.ExistingEntry?.Description == "edited"));
    }

    private static async Task ADeletedEntry_RefusesTheSave(Database database, bool refuses)
    {
        var reviewed = await Seed(database, "in both", "reviewed");
        var (result, deleteError) = await SaveCashWhile(database, reviewed, async context =>
        {
            context.Remove(await context.CurrencyEntries.SingleAsync(entry => entry.Description == "reviewed", Ct));
            await context.SaveChangesAsync(Ct);
        });

        AssertOnlyOneSucceeded(result.Saved, deleteError, refuses);
        Assert.Equal(result.Saved ? ["in both", "surplus"] : ["in both"], await Stored(database));
    }

    private static async Task AnEditedBondEntry_IsNotRemoved(Database database, bool refuses)
    {
        await using (var context = database.NewContext())
        {
            // SQL Server gives the id itself; the first bond of a new database gets 1.
            var bond = new BondDetails("Sample bond", "Issuer", new(2020, 1, 1), new(2020, 1, 31), [], new Currency(9000, "TST", "T"));
            context.Add(bond);
            await context.SaveChangesAsync(Ct);
            Assert.Equal(_bondId, bond.Id);
            context.AddRange(BondEntry(database, "in both", 10m, 8), BondEntry(database, "reviewed", 11m, 12));
            await context.SaveChangesAsync(Ct);
        }

        BondImportReviewedDay reviewed;
        await using (var context = database.NewContext())
            reviewed = new(DateOnly.FromDateTime(_day), _bondId, SavedEntriesFingerprint.Of(await context.BondEntries.AsNoTracking().ToListAsync(Ct)));

        var (result, editError) = await SaveWhile<BondEntry, BondImportResult>(database, context => new BondEntryRepository(context),
            (repository, context) => new BondImportService(repository, NoLimit(), new EfAtomicOperation(context), Mock.Of<ICacheInvalidator>(), NullLogger<BondImportService>.Instance)
                .ReplaceOwnerDays(database.UserIds[0], _bondFile, [reviewed], Ct),
            async context =>
            {
                (await context.BondEntries.SingleAsync(entry => entry.Description == "reviewed", Ct)).Description = "edited";
                await context.SaveChangesAsync(Ct);
            });

        Assert.Empty(result.Errors);
        AssertOnlyOneSucceeded(result.ReviewedDays.Count == 0, editError, refuses);
        await using var after = database.NewContext();
        Assert.Equal(result.ReviewedDays.Count == 0 ? ["in both", "surplus"] : ["edited", "in both"],
            await after.BondEntries.AsNoTracking().Select(entry => entry.Description).OrderBy(description => description).ToListAsync(Ct));
    }

    private static void AssertOnlyOneSucceeded(bool saved, Exception? otherError, bool refuses)
    {
        Assert.Equal(saved, otherError is not null);
        if (refuses) Assert.False(saved);
    }

    // Only the entries that were read are removed, so an entry added meanwhile stays as if it were added right after the save.
    private static async Task AnAddedEntry_Stays(Database database)
    {
        var reviewed = await Seed(database, "in both", "reviewed");
        var (result, addError) = await SaveCashWhile(database, reviewed, async context =>
        {
            context.Add(Entry(database, "added", 3m, 20));
            await context.SaveChangesAsync(Ct);
        });

        // The entry stays whether the save came first or was refused; an add that failed told its user so.
        var stored = await Stored(database);
        Assert.Equal(addError is null, stored.Contains("added"));
        Assert.Equal(result.Saved, stored.Contains("surplus"));
        Assert.Equal(!result.Saved, stored.Contains("reviewed"));
        Assert.True(result.Saved || addError is null);
    }

    private static async Task TheSameChoicesAtOnce_AreSavedOnce(Database database)
    {
        var reviewed = await Seed(database, "in both");
        var (result, otherError) = await SaveCashWhile(database, reviewed, async context =>
            Assert.True((await SaveCash(new CashEntryRepository(context), context, database, reviewed)).Saved));

        Assert.Null(otherError);
        Assert.True(result.Saved);
        Assert.Equal(["in both", "surplus"], await Stored(database));
    }

    private static async Task TheConnection_GetsItsUsualIsolationLevelBack(Database database)
    {
        await using var context = database.NewContext();
        await context.Database.OpenConnectionAsync(Ct);
        const string level = "SELECT transaction_isolation_level AS Value FROM sys.dm_exec_sessions WHERE session_id = @@SPID";

        var inside = await new EfAtomicOperation(context).ExecuteSerializableAsync(token => context.Database.SqlQueryRaw<short>(level).SingleAsync(token), Ct);

        Assert.Equal(4, inside); // serializable
        Assert.Equal(2, await context.Database.SqlQueryRaw<short>(level).SingleAsync(Ct)); // read committed
    }

    private static Task<(CashDaysReplacement Result, Exception? OtherError)> SaveCashWhile(
        Database database, IReadOnlyDictionary<DateOnly, string> reviewed, Func<AppDbContext, Task> change) =>
        SaveWhile<CashEntry, CashDaysReplacement>(database, context => new CashEntryRepository(context),
            (repository, context) => SaveCash(repository, context, database, reviewed), change);

    private static Task<CashDaysReplacement> SaveCash(
        ITransactionEntryRepository<CashEntry> repository, AppDbContext context, Database database, IReadOnlyDictionary<DateOnly, string> reviewed) =>
        new CashImportService(repository, NoLimit(), new EfAtomicOperation(context), NullLogger<CashImportService>.Instance)
            .ReplaceOwnerDays(database.UserIds[0], DefaultCurrency.PLN.Id, _file, reviewed, Ct);

    // The other request starts when the save has read the day. It gets two seconds: it is over by then or waits for the save.
    private static async Task<(TResult Result, Exception? OtherError)> SaveWhile<TEntry, TResult>(
        Database database,
        Func<AppDbContext, ITransactionEntryRepository<TEntry>> createRepository,
        Func<ITransactionEntryRepository<TEntry>, AppDbContext, Task<TResult>> save,
        Func<AppDbContext, Task> change)
    {
        await using var context = database.NewContext();
        var repository = createRepository(context);
        Task? other = null;
        var paused = new Mock<ITransactionEntryRepository<TEntry>>();
        paused.Setup(x => x.GetByOwner(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns((int user, int partition, DateTime start, DateTime end, CancellationToken token) => ReadThenPause(repository.GetByOwner(user, partition, start, end, token), token));
        paused.Setup(x => x.DeleteByOwner(It.IsAny<int>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .Returns((int user, IReadOnlyCollection<long> ids, CancellationToken token) => repository.DeleteByOwner(user, ids, token));
        paused.Setup(x => x.Add(It.IsAny<IEnumerable<TEntry>>(), It.IsAny<CancellationToken>()))
            .Returns((IEnumerable<TEntry> entries, CancellationToken token) => repository.Add(entries, token));

        var result = await save(paused.Object, context);
        return (result, await Record.ExceptionAsync(() => other!));

        async IAsyncEnumerable<TEntry> ReadThenPause(IAsyncEnumerable<TEntry> entries, [EnumeratorCancellation] CancellationToken token)
        {
            await foreach (var entry in entries.WithCancellation(token)) yield return entry;
            if (other is not null) yield break;

            other = Task.Run(async () =>
            {
                await using var otherContext = database.NewContext();
                await change(otherContext);
            }, token);
            await Task.WhenAny(other, Task.Delay(TimeSpan.FromSeconds(2), token));
        }
    }

    private static async Task<IReadOnlyDictionary<DateOnly, string>> Seed(Database database, params string[] descriptions)
    {
        await using var context = database.NewContext();
        await context.CurrencyEntries.ExecuteDeleteAsync(Ct);
        context.AddRange(descriptions.Select((description, index) => Entry(database, description, 10m + index, 8 + index * 4)));
        await context.SaveChangesAsync(Ct);
        return new Dictionary<DateOnly, string>
        {
            [DateOnly.FromDateTime(_day)] = SavedEntriesFingerprint.Of(await context.CurrencyEntries.AsNoTracking().ToListAsync(Ct)),
        };
    }

    private static CashEntry Entry(Database database, string description, decimal value, int hour) =>
        new(0, _day.AddHours(hour), value) { UserId = database.UserIds[0], CurrencyId = DefaultCurrency.PLN.Id, Description = description, Labels = [] };

    private static BondEntry BondEntry(Database database, string description, decimal value, int hour) =>
        new(0, _day.AddHours(hour), value, _bondId) { UserId = database.UserIds[0], Description = description, Labels = [] };

    private static async Task<List<string>> Stored(Database database)
    {
        await using var context = database.NewContext();
        return await context.CurrencyEntries.AsNoTracking().Select(entry => entry.Description).OrderBy(description => description).ToListAsync(Ct);
    }

    private static ImportEntryLimitValidator NoLimit()
    {
        var plan = new Mock<IUserPlanVerifier>();
        plan.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
        return new(plan.Object);
    }
}