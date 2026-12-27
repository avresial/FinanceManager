using FinanceManager.Api.Migrations;
using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Features.Assets.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class MissingPriceDatabaseTests
{
    private static readonly DateOnly _month = new(2026, 9, 1);
    private static readonly DateOnly _today = Day(10);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task MonthlyGaps_UseHistoricalPositionsAndExplainOnlyObservedAbsences(string provider)
    {
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(Ct), $"Docker is required for {provider}.");
        var container = $"fm-price-gaps-{Guid.NewGuid():N}";
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "PostgreSql")
                options.UseNpgsql(await DisposableDatabaseServer.StartPostgres(container, Ct), builder => builder.MigrationsAssembly("FinanceManager.Api"));
            else
                options.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(container, Ct));
            options.UseOpenIddict();
            await using AppDbContext db = new(options.Options);
            if (provider == "PostgreSql")
            {
                await db.GetService<IMigrator>().MigrateAsync(nameof(AddMissingPriceDecisions), Ct);
            }
            else
            {
                // SQL Server starts from the current model because the oldest migrations use PostgreSQL-specific DDL.
                await db.Database.EnsureCreatedAsync(Ct);
                var migration = new AddMissingPriceDecisions { ActiveProvider = db.Database.ProviderName! };
                var generator = db.GetService<IMigrationsSqlGenerator>();
                foreach (var command in generator.Generate(migration.DownOperations).Concat(generator.Generate(migration.UpOperations)))
                    await db.Database.ExecuteSqlRawAsync(command.CommandText, Ct);
            }

            await CheckRules(db);
        }
        finally
        {
            await DisposableDatabaseServer.Remove(container);
        }
    }

    [Fact]
    public async Task Decisions_ValidateAndUndoWithoutWritingPrices()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using AppDbContext db = new(options);
        await CheckRules(db);
    }

    [Theory]
    [InlineData(false, 1, MissingPriceCause.Unknown)]
    [InlineData(false, 3, MissingPriceCause.SourceGaveNoPrice)]
    [InlineData(true, 3, MissingPriceCause.Unknown)]
    public async Task CauseAtMonthStart_UsesAllBoundarySourcesAndThePublishingWindow(
        bool secondProvider, int daysUntilAnswer, MissingPriceCause expected)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using AppDbContext db = new(options);
        var listing = Listing("BOUNDARY", "EUR", MarketDataProvider.AlphaVantage);
        var source = listing.MarketDataSymbols.Single();
        source.PricesAskedAt = Day(1).AddDays(daysUntilAnswer).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var previous = Day(1).AddDays(-1);
        db.Assets.Add(new() { Name = "Invented boundary fund", Type = AssetType.ETF, Listings = [listing] });
        db.InvestmentTransactions.AddRange(
            Trade(listing, 1, previous, InvestmentTransactionType.Buy),
            Trade(listing, 1, Day(2), InvestmentTransactionType.Sell));
        db.PriceQuotes.AddRange(Quote(listing, source, previous, 5m), Quote(listing, null, previous, 7m));
        if (secondProvider)
        {
            var other = new MarketDataSymbol
            {
                Symbol = "BOUNDARY-OTHER",
                Provider = MarketDataProvider.Eodhd,
                AssetListing = listing,
                PricesAskedFrom = _month,
                PricesAskedAt = source.PricesAskedAt
            };
            db.PriceQuotes.Add(Quote(listing, other, previous, 6m));
        }

        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        var report = await new MissingPriceService(new MissingPriceRepository(db)).ReadMonth(_month, _today, Ct);
        var group = Assert.Single(report.Groups);
        Assert.Equal(expected, group.Cause);
        Assert.Equal(new PriorListingPrice(previous, 7m, "EUR"), Assert.Single(group.Days).LastPrice);
    }

    /// <summary>
    /// Two held listings of one exchange miss Day(3) and share one provider. Each case differs in who gave a price that day.
    /// </summary>
    [Theory]
    [InlineData("holiday", MissingPriceCause.ExchangeWithoutPrices)]
    [InlineData("provider outage", MissingPriceCause.SourceGaveNoPrice)]
    [InlineData("common holiday", MissingPriceCause.SourceGaveNoPrice)]
    [InlineData("one listing only", MissingPriceCause.SourceGaveNoPrice)]
    [InlineData("elsewhere by another provider", MissingPriceCause.SourceGaveNoPrice)]
    [InlineData("elsewhere by hand", MissingPriceCause.SourceGaveNoPrice)]
    [InlineData("same exchange priced", MissingPriceCause.SourceGaveNoPrice)]
    [InlineData("outside evidence window", MissingPriceCause.SourceGaveNoPrice)]
    public async Task ExchangeServedByOneProvider_NeedsThatProviderWorkingElsewhere(string scenario, MissingPriceCause expected)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using AppDbContext db = new(options);
        var first = Listing("ONE", "EUR", MarketDataProvider.AlphaVantage, "XONE");
        var second = Listing("TWO", "EUR", MarketDataProvider.AlphaVantage, "XONE");
        var elsewhere = Listing("ELSEWHERE", "USD", MarketDataProvider.AlphaVantage, "XTWO");
        var otherProvider = Listing("OTHER", "USD", MarketDataProvider.Eodhd, "XTWO");
        var unheld = Listing("UNHELD", "EUR", MarketDataProvider.AlphaVantage, "XONE");
        AssetListing[] all = [first, second, elsewhere, otherProvider, unheld];
        db.Assets.Add(new() { Name = "Invented exchange fund", Type = AssetType.ETF, Listings = [.. all] });

        List<AssetListing> held = scenario == "one listing only" ? [first] : [first, second];
        if (scenario == "common holiday") held.Add(elsewhere);
        var gapDay = scenario == "outside evidence window" ? Day(15) : Day(3);
        db.InvestmentTransactions.AddRange(held.SelectMany(listing => new[]
        {
            Trade(listing, 1, Day(2), InvestmentTransactionType.Buy),
            Trade(listing, 1, scenario == "outside evidence window" ? Day(16) : Day(4), InvestmentTransactionType.Sell)
        }));
        var quoteDays = scenario == "outside evidence window" ? new[] { Day(2), Day(26) } : new[] { Day(2), Day(4) };
        if (scenario == "outside evidence window")
            foreach (var listing in all)
                listing.MarketDataSymbols.Single().PricesAskedAt = Day(30).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        db.PriceQuotes.AddRange(all.SelectMany(listing => quoteDays.Select(day =>
            Quote(listing, listing.MarketDataSymbols.Single(), day, 5m))));
        if (scenario is "holiday" or "one listing only" or "same exchange priced")
            db.PriceQuotes.Add(Quote(elsewhere, elsewhere.MarketDataSymbols.Single(), Day(3), 7m));
        if (scenario == "outside evidence window")
        {
            db.PriceQuotes.Add(Quote(elsewhere, elsewhere.MarketDataSymbols.Single(), gapDay, 7m));
        }
        if (scenario == "elsewhere by another provider")
            db.PriceQuotes.Add(Quote(otherProvider, otherProvider.MarketDataSymbols.Single(), Day(3), 7m));
        if (scenario == "elsewhere by hand")
            db.PriceQuotes.Add(Quote(elsewhere, null, Day(3), 7m));
        if (scenario == "same exchange priced")
            db.PriceQuotes.Add(Quote(unheld, unheld.MarketDataSymbols.Single(), Day(3), 7m));
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        var report = await new MissingPriceService(new MissingPriceRepository(db)).ReadMonth(
            _month, scenario == "outside evidence window" ? Day(30) : _today, Ct);
        var group = Assert.Single(report.Groups, group => group.Cause == expected);
        Assert.Equal(expected, group.Cause);
        if (scenario == "outside evidence window")
        {
            Assert.Contains(group.Days, day => day.Day == gapDay);
            Assert.DoesNotContain(report.Groups, group => group.Cause == MissingPriceCause.ExchangeWithoutPrices);
        }
        else
        {
            Assert.Equal(expected == MissingPriceCause.ExchangeWithoutPrices ? "XONE" : null, group.ExchangeMic);
            Assert.All(group.Days, day => Assert.Equal(gapDay, day.Day));
        }

        // The page offers "closed that day" per exchange, so every gap must lead to its exchange, also in a source group.
        var exchanges = report.Listings.ToDictionary(listing => listing.ListingId, listing => listing.ExchangeMic);
        var daysToCheck = scenario == "outside evidence window"
            ? group.Days.Where(day => day.Day == gapDay)
            : group.Days;
        Assert.Equal(held.ToDictionary(listing => listing.Id, listing => listing.ExchangeMic),
            daysToCheck.ToDictionary(day => day.ListingId, day => exchanges[day.ListingId]));
    }

    private static async Task CheckRules(AppDbContext db)
    {
        var first = Listing("FIRST", "EUR", MarketDataProvider.AlphaVantage);
        var second = Listing("SECOND", "USD", MarketDataProvider.Eodhd);
        var unheld = Listing("OTHER", "USD", MarketDataProvider.Eodhd);
        var old = new MarketDataSymbol { Symbol = "FIRST-OLD", Provider = MarketDataProvider.AlphaVantage, IsEnabled = false };
        first.MarketDataSymbols.Add(old);
        db.Assets.Add(new() { Name = "Invented fund", Type = AssetType.ETF, Listings = [first, second, unheld] });

        var earlier = Day(1).AddDays(-1);
        var current = first.MarketDataSymbols.First();
        var secondSource = second.MarketDataSymbols.Single();
        db.InvestmentTransactions.AddRange(
            Trade(first, 1, earlier, InvestmentTransactionType.Buy),
            Trade(first, 2, earlier, InvestmentTransactionType.Sell),
            Trade(second, 1, Day(2), InvestmentTransactionType.Buy),
            Trade(second, 1, Day(8), InvestmentTransactionType.Sell));
        db.PriceQuotes.AddRange(
            Quote(first, old, earlier, 3m),
            Quote(first, current, earlier, 5m),
            Quote(first, current, Day(2), 8m),
            Quote(first, null, Day(2), 9m),
            Quote(first, current, Day(7), 10m),
            Quote(second, secondSource, earlier, 20m),
            Quote(second, secondSource, Day(7), 21m),
            Quote(unheld, unheld.MarketDataSymbols.Single(), Day(3), 30m));
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        var repository = new MissingPriceRepository(db);
        var activity = await repository.ReadExchangeMarketDays(
            _month.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), _today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), Ct);
        ExchangePriceActivity[] expectedActivity =
        [
            new("xnas alt", Day(2), MarketDataProvider.AlphaVantage),
            new("xnas alt", Day(3), MarketDataProvider.Eodhd),
            new("xnas alt", Day(7), MarketDataProvider.AlphaVantage),
            new("xnas alt", Day(7), MarketDataProvider.Eodhd)
        ];
        Assert.Equal(expectedActivity, activity.OrderBy(row => row.Day).ThenBy(row => row.Provider));

        var service = new MissingPriceService(repository);
        var result = await service.ReadMonth(_month, _today, Ct);
        Assert.Equal(2, result.Listings.Count);
        Assert.DoesNotContain(Flatten(result), day => day.Day.Day is 5 or 6 or >= 10);
        Assert.DoesNotContain(Flatten(result), day => day.ListingId == second.Id && day.Day.Day is 1 or >= 8);
        var alpha = Assert.Single(result.Groups, group => group.Provider == MarketDataProvider.AlphaVantage);
        Assert.Equal(new PriorListingPrice(earlier, 5m, "EUR"), Assert.Single(alpha.Days, day => day.Day == Day(1)).LastPrice);
        Assert.Equal(new PriorListingPrice(Day(2), 9m, "EUR"), Assert.Single(alpha.Days, day => day.Day == Day(3)).LastPrice);
        var exchange = Assert.Single(result.Groups, group => group.Cause == MissingPriceCause.ExchangeWithoutPrices);
        Assert.Equal("xnas alt", exchange.ExchangeMic);
        Assert.Equal(2, exchange.Days.Count);
        Assert.All(exchange.Days, day => Assert.Equal(Day(4), day.Day));
        var unknown = Assert.Single(result.Groups, group => group.Cause == MissingPriceCause.Unknown);
        Assert.Contains(unknown.Days, day => day.Day == Day(9));

        var decisions = new MissingPriceDecisions(true, [new("xnas alt", Day(4))], [new(first.Id, Day(3))]);
        Assert.Null(await service.SaveDecisions(_month, _today, decisions, Ct));
        Assert.Null(await service.SaveDecisions(_month, _today, decisions, Ct));
        result = await service.ReadMonth(_month, _today, Ct);
        Assert.DoesNotContain(Flatten(result), day => day.Day == Day(4) || (day.Day == Day(3) && day.ListingId == first.Id));
        Assert.Single(result.Closures);
        Assert.Single(result.AcceptedDays);
        Assert.NotNull(await service.SaveDecisions(_month, _today, decisions with { Closures = [new("FAKE", Day(4))] }, Ct));
        Assert.NotNull(await service.SaveDecisions(_month, _today, decisions with { AcceptedDays = [new(unheld.Id, Day(1))] }, Ct));
        Assert.NotNull(await service.SaveDecisions(_month, _today, decisions with { AcceptedDays = [new(first.Id, Day(5))] }, Ct));
        Assert.Null(await service.SaveDecisions(_month, _today, decisions with { Apply = false }, Ct));
        Assert.Null(await service.SaveDecisions(_month, _today, decisions with { Apply = false }, Ct));
        result = await service.ReadMonth(_month, _today, Ct);
        Assert.Empty(result.Closures);
        Assert.Empty(result.AcceptedDays);
        Assert.Equal(2, Flatten(result).Count(day => day.Day == Day(4)));
        Assert.Contains(Flatten(result), day => day.Day == Day(3) && day.ListingId == first.Id);
        Assert.Equal(8, await db.PriceQuotes.CountAsync(Ct));
    }

    private static IEnumerable<MissingPriceDay> Flatten(MissingPriceMonth month) => month.Groups.SelectMany(group => group.Days);

    private static DateOnly Day(int day) => new(2026, 9, day);

    private static AssetListing Listing(string ticker, string currency, MarketDataProvider provider,
        string exchange = "xnas alt") => new()
        {
            Ticker = ticker,
            TradingCurrency = currency,
            ExchangeMic = exchange,
            MarketDataSymbols =
            [
                new()
                {
                    Provider = provider,
                    Symbol = ticker,
                    PricesAskedFrom = _month,
                    PricesAskedAt = Day(8).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
                }
            ]
        };

    private static PriceQuote Quote(AssetListing listing, MarketDataSymbol? source, DateOnly day, decimal price) => new()
    {
        AssetListing = listing,
        MarketDataSymbol = source,
        Provider = source?.Provider ?? MarketDataProvider.Manual,
        QuoteType = source is null ? PriceQuoteType.Manual : PriceQuoteType.EndOfDay,
        Price = price,
        PriceTime = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        Currency = listing.TradingCurrency!
    };

    private static InvestmentTransaction Trade(AssetListing listing, int owner, DateOnly day, InvestmentTransactionType type) => new()
    {
        UserId = owner,
        AssetListing = listing,
        TradeDate = day,
        Type = type,
        Quantity = 1,
        UnitPrice = 1,
        Currency = listing.TradingCurrency!
    };
}