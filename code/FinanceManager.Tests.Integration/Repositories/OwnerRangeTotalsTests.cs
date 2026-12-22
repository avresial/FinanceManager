using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Portfolio.Dividends.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// The range totals behind the Transactions page's Range change card, on every provider: one grouped sum per currency of exactly the rows
/// the history would list for the same range, currency and search filters, never another owner's. Whole amounts keep SQLite's
/// decimal-as-TEXT storage out of the assertions. PostgreSQL and SQL Server run when <c>FM_SEARCH_{PROVIDER}_CONNECTION</c> is set.
/// </summary>
[Trait("Category", "Integration")]
public class OwnerRangeTotalsTests
{
    private const int _owner = 5;
    private const int _other = 6;
    private static readonly DateTime _day = new(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Cash_SumsPerCurrency_WithinTheRange_AndHonoursCurrencyAndSearch(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TotalsDatabase.Create(provider);
        var context = database.Context;
        context.Currencies.AddRange(DefaultCurrency.PLN, DefaultCurrency.USD);
        context.CurrencyEntries.AddRange(
            Cash(1, _owner, 0, _day.AddDays(-1), 1000, "before the range"),
            Cash(2, _owner, 0, _day, -30, "Rent"),
            Cash(3, _owner, 0, _day.AddHours(5), 5, "Refund", contractor: "Corner SHOP"),
            Cash(4, _owner, 1, _day.AddHours(1), 50, "Transfer"),
            Cash(5, _owner, 0, _day.AddDays(2), -20, "Corner shop"),
            Cash(6, _owner, 0, _day.AddDays(9), 70, "after the range"),
            Cash(7, _other, 0, _day, 900, "Corner shop"));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        var repository = new CashTransactionRepository(context);

        var all = await repository.GetRangeTotals(_owner, Query(), ct);
        Assert.Equal([new OwnerRangeTotal("PLN", -45, 3), new OwnerRangeTotal("USD", 50, 1)], all.OrderBy(t => t.Currency));

        Assert.Equal([new OwnerRangeTotal("USD", 50, 1)], await repository.GetRangeTotals(_owner, Query(currencies: [" usd "]), ct));
        Assert.Equal([new OwnerRangeTotal("PLN", -15, 2)], await repository.GetRangeTotals(_owner, Query(search: "shop"), ct));
        Assert.Equal([new OwnerRangeTotal("PLN", 5, 1), new OwnerRangeTotal("USD", 50, 1)],
            (await repository.GetRangeTotals(_owner, Query(direction: TransactionFlow.In), ct)).OrderBy(t => t.Currency));
        Assert.Equal([new OwnerRangeTotal("PLN", -50, 2)], await repository.GetRangeTotals(_owner, Query(direction: TransactionFlow.Out), ct));
        Assert.Empty(await repository.GetRangeTotals(_owner, Query(search: "absent"), ct));
        // A cursor only pages the history; the totals always cover the whole range.
        Assert.Equal(all.OrderBy(t => t.Currency), (await repository.GetRangeTotals(_owner, Query() with { Boundary = new(_day, 2, false) }, ct)).OrderBy(t => t.Currency));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Bond_SumsUnitsPerBondCurrency_AndSearchesTheBondName(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TotalsDatabase.Create(provider);
        var context = database.Context;
        var pln = DefaultCurrency.PLN;
        var usd = DefaultCurrency.USD;
        context.Set<BondDetails>().AddRange(Definition(7, "EDO1235", pln), Definition(8, "Treasury USD", usd));
        context.BondEntries.AddRange(
            Bond(1, _owner, 7, _day, 15),
            Bond(2, _owner, 7, _day.AddHours(2), -5),
            Bond(3, _owner, 8, _day.AddHours(1), 4),
            Bond(4, _owner, 7, _day.AddDays(9), 100),
            Bond(5, _other, 7, _day, 900));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        var repository = new BondTransactionRepository(context);

        Assert.Equal([new OwnerRangeTotal("PLN", 10, 2), new OwnerRangeTotal("USD", 4, 1)], (await repository.GetRangeTotals(_owner, Query(), ct)).OrderBy(t => t.Currency));
        Assert.Equal([new OwnerRangeTotal("PLN", 10, 2)], await repository.GetRangeTotals(_owner, Query(search: "edo"), ct));
        Assert.Equal([new OwnerRangeTotal("USD", 4, 1)], await repository.GetRangeTotals(_owner, Query(currencies: ["USD"]), ct));
        Assert.Equal([new OwnerRangeTotal("PLN", 15, 1), new OwnerRangeTotal("USD", 4, 1)],
            (await repository.GetRangeTotals(_owner, Query(direction: TransactionFlow.In), ct)).OrderBy(t => t.Currency));
        Assert.Equal([new OwnerRangeTotal("PLN", -5, 1)], await repository.GetRangeTotals(_owner, Query(direction: TransactionFlow.Out), ct));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Trades_SumTheCashImpactPerTradeCurrency_WithFees(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TotalsDatabase.Create(provider);
        var context = database.Context;
        context.AssetListings.AddRange(Listing(11, "CSPX", "iShares Core S&P 500"), Listing(12, "CDR", "CD Projekt"));
        context.InvestmentTransactions.AddRange(
            // Buys cost their gross value plus the fee, sales bring in their gross value less the fee.
            Trade(1, _owner, 11, InvestmentTransactionType.Buy, 2, 100, "USD", _day, fee: 1),
            Trade(2, _owner, 11, InvestmentTransactionType.Sell, 1, 120, "USD", _day.AddHours(3), fee: 2),
            Trade(3, _owner, 12, InvestmentTransactionType.Buy, 10, 50, "PLN", _day.AddDays(1)),
            Trade(4, _owner, 12, InvestmentTransactionType.Buy, 10, 50, "PLN", _day.AddDays(9)),
            Trade(5, _other, 11, InvestmentTransactionType.Buy, 1, 100, "USD", _day));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        var repository = new InvestmentTransactionRepository(context);

        Assert.Equal([new OwnerRangeTotal("PLN", -500, 1), new OwnerRangeTotal("USD", -83, 2)],
            (await repository.GetRangeTotalsByUser(_owner, Query(), ct)).OrderBy(t => t.Currency));
        Assert.Equal([new OwnerRangeTotal("USD", -83, 2)], await repository.GetRangeTotalsByUser(_owner, Query(search: "s&p"), ct));
        Assert.Equal([new OwnerRangeTotal("PLN", -500, 1)], await repository.GetRangeTotalsByUser(_owner, Query(currencies: ["pln"]), ct));
        Assert.Equal([new OwnerRangeTotal("USD", 118, 1)], await repository.GetRangeTotalsByUser(_owner, Query(direction: TransactionFlow.In), ct));
        Assert.Equal([new OwnerRangeTotal("PLN", -500, 1), new OwnerRangeTotal("USD", -201, 1)],
            (await repository.GetRangeTotalsByUser(_owner, Query(direction: TransactionFlow.Out), ct)).OrderBy(t => t.Currency));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Trades_CountUnpricedRowsPerCurrency_WhileStillCountingFees(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TotalsDatabase.Create(provider);
        var context = database.Context;
        context.AssetListings.AddRange(Listing(11, "CSPX", "iShares Core S&P 500"), Listing(12, "CDR", "CD Projekt"));
        context.InvestmentTransactions.AddRange(
            Trade(1, _owner, 11, InvestmentTransactionType.Buy, 2, 100, "USD", _day, fee: 1),
            Trade(2, _owner, 11, InvestmentTransactionType.Buy, 3, 0, "USD", _day.AddHours(1), fee: 2),
            Trade(3, _owner, 11, InvestmentTransactionType.Sell, 1, 0, "USD", _day.AddHours(2), fee: 3),
            Trade(4, _owner, 12, InvestmentTransactionType.Buy, 10, 50, "PLN", _day.AddDays(1)),
            // Outside the range and another owner's unpriced trades must not affect the unpriced count.
            Trade(5, _owner, 11, InvestmentTransactionType.Buy, 1, 0, "USD", _day.AddDays(9), fee: 4),
            Trade(6, _other, 11, InvestmentTransactionType.Buy, 1, 0, "USD", _day, fee: 4));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        var repository = new InvestmentTransactionRepository(context);

        Assert.Equal(
            [new OwnerRangeTotal("PLN", -500, 1, UnpricedCount: 0), new OwnerRangeTotal("USD", -206, 3, UnpricedCount: 2)],
            (await repository.GetRangeTotalsByUser(_owner, Query(), ct)).OrderBy(t => t.Currency));
        Assert.Equal([new OwnerRangeTotal("PLN", -500, 1, UnpricedCount: 0)],
            await repository.GetRangeTotalsByUser(_owner, Query(search: "projekt"), ct));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Dividends_SumCashReceivedPerPayoutCurrency_UsingTheHistoryFilters(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TotalsDatabase.Create(provider);
        var context = database.Context;
        context.AssetListings.AddRange(Listing(11, "CSPX", "iShares Core S&P 500"), Listing(12, "CDR", "CD Projekt"));
        context.DividendPayments.AddRange(
            Payment(_owner, 11, _day, "EUR", 1.23456789m, "Special"),
            Payment(_owner, 11, _day.AddDays(1), "EUR", 2.76543211m, null),
            Payment(_owner, 12, _day.AddDays(3), "USD", 20m, "Special"),
            Payment(_owner, 11, _day.AddDays(-1), "USD", 100m, "Special"),
            Payment(_owner, 11, _day.AddDays(4), "USD", 200m, "Special"),
            Payment(_other, 11, _day, "EUR", 900m, "Special"));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        var repository = new DividendPaymentRepository(context);

        var all = await repository.GetRangeTotals(_owner, Query(), ct);
        Assert.Equal([new OwnerRangeTotal("EUR", 4m, 2), new OwnerRangeTotal("USD", 20m, 1)], all.OrderBy(t => t.Currency));
        Assert.Equal([new OwnerRangeTotal("EUR", 4m, 2)], await repository.GetRangeTotals(_owner, Query(search: "cspx"), ct));
        Assert.Equal([new OwnerRangeTotal("EUR", 4m, 2)], await repository.GetRangeTotals(_owner, Query(search: "s&p"), ct));
        Assert.Equal([new OwnerRangeTotal("EUR", 1.23456789m, 1)],
            await repository.GetRangeTotals(_owner, Query(currencies: [" eur "], search: "special"), ct));
        Assert.Equal([new OwnerRangeTotal("EUR", 2.76543211m, 1)],
            await repository.GetRangeTotals(_owner, Query(currencies: ["EUR"]) with { Start = _day.AddHours(1) }, ct));
        Assert.Equal(all.OrderBy(t => t.Currency),
            (await repository.GetRangeTotals(_owner, Query() with { Boundary = new(_day, 1, false), Take = 1 }, ct)).OrderBy(t => t.Currency));
        // An intraday window after midnight cannot contain any payment placed at UTC midnight; both GetHistory and GetRangeTotals short-circuit.
        var emptyWindow = new OwnerHistoryQuery(_day.AddHours(1), _day.AddHours(2), Take: 10);
        Assert.Empty(await repository.GetHistory(_owner, emptyWindow, ct));
        Assert.Empty(await repository.GetRangeTotals(_owner, emptyWindow, ct));
        // Dividends count as In, so Out short-circuits both GetHistory and GetRangeTotals.
        Assert.Equal(all.OrderBy(t => t.Currency), (await repository.GetRangeTotals(_owner, Query(direction: TransactionFlow.In), ct)).OrderBy(t => t.Currency));
        Assert.Empty(await repository.GetRangeTotals(_owner, Query(direction: TransactionFlow.Out), ct));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Days_AreTheDistinctUtcDaysOfTheOwnersFilteredRows(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TotalsDatabase.Create(provider);
        var context = database.Context;
        var pln = DefaultCurrency.PLN;
        context.Currencies.AddRange(pln, DefaultCurrency.USD);
        context.Set<BondDetails>().Add(Definition(7, "EDO1235", pln));
        context.AssetListings.Add(Listing(11, "CSPX", "iShares Core S&P 500"));
        context.CurrencyEntries.AddRange(
            Cash(1, _owner, 0, _day, -30, "Rent"),
            // The last moment of a UTC day still belongs to it, whatever the server's time zone.
            Cash(2, _owner, 0, _day.AddDays(1).AddSeconds(-1), 5, "Refund"),
            Cash(3, _owner, 1, _day.AddDays(2).AddHours(1), 50, "Transfer"),
            Cash(4, _owner, 0, _day.AddDays(9), 70, "after the range"),
            Cash(5, _other, 0, _day.AddDays(1), 900, "Rent"));
        context.BondEntries.AddRange(
            Bond(1, _owner, 7, _day.AddHours(5), 15), Bond(2, _owner, 7, _day.AddHours(9), -5), Bond(3, _other, 7, _day.AddDays(1), 1));
        context.InvestmentTransactions.AddRange(
            Trade(1, _owner, 11, InvestmentTransactionType.Buy, 2, 100, "USD", _day.AddDays(1)),
            Trade(2, _owner, 11, InvestmentTransactionType.Sell, 1, 100, "USD", _day.AddDays(1)),
            Trade(3, _other, 11, InvestmentTransactionType.Buy, 1, 100, "USD", _day));
        context.DividendPayments.AddRange(
            Payment(_owner, 11, _day, "EUR", 1m, "Special"), Payment(_owner, 11, _day, "USD", 2m, null),
            Payment(_owner, 11, _day.AddDays(3), "USD", 3m, null), Payment(_other, 11, _day.AddDays(1), "USD", 4m, null));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        var day = DateOnly.FromDateTime(_day);
        var cash = new CashTransactionRepository(context);
        var dividends = new DividendPaymentRepository(context);

        Assert.Equal([day, day.AddDays(2)], (await cash.GetDays(_owner, Query(), ct)).Order());
        Assert.Equal([day], await cash.GetDays(_owner, Query(search: "rent"), ct));
        Assert.Equal([day.AddDays(2)], await cash.GetDays(_owner, Query(currencies: ["usd"]), ct));
        // A cursor only pages the history; the days always cover the whole range, here all of history as the date picker asks for it.
        var history = Query() with { Start = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), Boundary = new(_day, 1, false) };
        Assert.Equal([day, day.AddDays(2)], (await cash.GetDays(_owner, history, ct)).Order());
        Assert.Equal([day], await new BondTransactionRepository(context).GetDays(_owner, Query(), ct));
        Assert.Equal([day.AddDays(1)], await new InvestmentTransactionRepository(context).GetDaysByUser(_owner, Query(), ct));
        Assert.Equal([day, day.AddDays(3)], (await dividends.GetDays(_owner, Query(), ct)).Order());
        Assert.Empty(await dividends.GetDays(_owner, Query(direction: TransactionFlow.Out), ct));
    }

    private static DividendPayment Payment(int owner, long listingId, DateTime date, string currency, decimal amount, string? notes) => new()
    {
        UserId = owner,
        AssetListingId = listingId,
        PaymentDate = DateOnly.FromDateTime(date),
        Currency = currency,
        Amount = amount,
        Notes = notes
    };

    private static OwnerHistoryQuery Query(IReadOnlyList<string>? currencies = null, string? search = null, TransactionFlow? direction = null) =>
        new(_day, _day.AddDays(3), 0, null, currencies, search, IncludeDetails: false, Direction: direction);

    private static CashEntry Cash(long id, int owner, int currencyId, DateTime date, decimal change, string description, string? contractor = null) =>
        new(id, date, change) { UserId = owner, CurrencyId = currencyId, Description = description, ContractorDetails = contractor };

    private static BondEntry Bond(long id, int owner, int definitionId, DateTime date, decimal change) =>
        new(id, date, change, definitionId) { UserId = owner };

    private static BondDetails Definition(int id, string name, Currency currency) =>
        new(name, "Issuer", DateOnly.FromDateTime(_day), DateOnly.FromDateTime(_day.AddYears(1)), [], currency) { Id = id };

    private static AssetListing Listing(long id, string ticker, string name) => new()
    {
        Id = id,
        Ticker = ticker,
        Asset = new Asset { Id = id, Name = name },
        ExchangeMic = "XNAS",
        ExchangeName = "Nasdaq",
        TradingCurrency = "USD"
    };

    private static InvestmentTransaction Trade(long id, int owner, long listingId, InvestmentTransactionType type, decimal quantity, decimal unitPrice,
        string currency, DateTime date, decimal? fee = null) => new()
        {
            EntryId = id,
            UserId = owner,
            AssetListingId = listingId,
            TradeDate = DateOnly.FromDateTime(date),
            Type = type,
            Quantity = quantity,
            UnitPrice = unitPrice,
            Currency = currency,
            Fee = fee
        };

    // Stable explicit IDs make the same assertions usable on every provider.
    private sealed class TotalsContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<CashEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondDetails>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<Asset>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<AssetListing>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<InvestmentTransaction>().Property(e => e.EntryId).ValueGeneratedNever();
        }
    }

    // Relational cases own disposable databases. Foreign keys are disabled only in this fixture so the identity graph stays out of the query contract.
    private sealed class TotalsDatabase(AppDbContext context, bool deleteDatabase) : IAsyncDisposable
    {
        public AppDbContext Context { get; } = context;

        public static async Task<TotalsDatabase> Create(string provider)
        {
            var ct = TestContext.Current.CancellationToken;
            var options = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "InMemory") options.UseInMemoryDatabase(Guid.NewGuid().ToString());
            else if (provider == "Sqlite") options.UseSqlite("Data Source=:memory:;Foreign Keys=False");
            else
            {
                var connection = Environment.GetEnvironmentVariable($"FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION");
                Assert.SkipUnless(!string.IsNullOrWhiteSpace(connection), $"Set FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION for disposable {provider} tests.");
                var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connection };
                builder["Database"] = $"fm_range_{Guid.NewGuid():N}";
                if (provider == "PostgreSql") options.UseNpgsql(builder.ConnectionString);
                else options.UseSqlServer(builder.ConnectionString);
            }
            var context = new TotalsContext(options.Options);
            if (provider == "Sqlite") await context.Database.OpenConnectionAsync(ct);
            await context.Database.EnsureCreatedAsync(ct);
            if (provider == "PostgreSql")
            {
                await context.Database.OpenConnectionAsync(ct);
                await context.Database.ExecuteSqlRawAsync("SET session_replication_role = replica", ct);
            }
            if (provider == "SqlServer")
                await context.Database.ExecuteSqlRawAsync("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL'", ct);
            return new TotalsDatabase(context, provider is "PostgreSql" or "SqlServer");
        }

        public async ValueTask DisposeAsync()
        {
            if (deleteDatabase) await Context.Database.EnsureDeletedAsync(CancellationToken.None);
            await Context.DisposeAsync();
        }
    }
}