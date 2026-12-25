using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Features.Assets.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Assets.Repositories;

[Trait("Category", "Unit")]
public class AssetReferenceDeletionTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Listing_WithTradeHistory_IsRefusedAsTransactionsAndKept()
    {
        await using var fixture = await Fixture.CreateAsync();
        var listing = fixture.Listing;
        fixture.Context.InvestmentTransactions.Add(Trade(listing.Id));
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<AssetReferenceConflictException>(() =>
            new AssetListingRepository(fixture.Context).Delete(listing.Id, TestContext.Current.CancellationToken));

        Assert.Equal(AssetReferenceConflictReason.Transactions, error.Reason);
        Assert.True(await fixture.Context.AssetListings.AnyAsync(x => x.Id == listing.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Listing_WithDividend_IsRefusedAsDividendsAndKept()
    {
        await using var fixture = await Fixture.CreateAsync();
        var listing = fixture.Listing;
        fixture.Context.DividendPayments.Add(new DividendPayment
        {
            UserId = 1,
            AssetListingId = listing.Id,
            PaymentDate = DateOnly.FromDateTime(_now.Date),
            Amount = 1m,
            Currency = "PLN",
            CreatedAt = _now,
            UpdatedAt = _now,
        });
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<AssetReferenceConflictException>(() =>
            new AssetListingRepository(fixture.Context).Delete(listing.Id, TestContext.Current.CancellationToken));

        Assert.Equal(AssetReferenceConflictReason.Dividends, error.Reason);
        Assert.True(await fixture.Context.AssetListings.AnyAsync(x => x.Id == listing.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Listing_WhenItIsTheOnlyOne_IsRefusedAsLastListingAndKept()
    {
        await using var fixture = await Fixture.CreateAsync(hasSiblingListing: false);

        var error = await Assert.ThrowsAsync<AssetReferenceConflictException>(() =>
            new AssetListingRepository(fixture.Context).Delete(fixture.Listing.Id, TestContext.Current.CancellationToken));

        Assert.Equal(AssetReferenceConflictReason.LastListing, error.Reason);
        Assert.True(await fixture.Context.AssetListings.AnyAsync(x => x.Id == fixture.Listing.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Asset_ToBeDeletedOnlyWhenEmpty_IsKeptWithAListing_AndDeletedWithoutOne()
    {
        await using var fixture = await Fixture.CreateAsync();
        AssetRepository repository = new(fixture.Context);

        var error = await Assert.ThrowsAsync<AssetReferenceConflictException>(() =>
            repository.Delete(fixture.Asset.Id, TestContext.Current.CancellationToken, onlyEmpty: true));

        Assert.Equal(AssetReferenceConflictReason.HasListings, error.Reason);
        Assert.True(await fixture.Context.AssetListings.AnyAsync(x => x.Id == fixture.Listing.Id, TestContext.Current.CancellationToken));

        var empty = await repository.Add(new() { Name = "Quillmere Fund" }, TestContext.Current.CancellationToken);
        Assert.True(await repository.Delete(empty.Id, TestContext.Current.CancellationToken, onlyEmpty: true));
    }

    [Fact]
    public async Task Asset_WithTradeHistoryOnItsListing_IsRefusedAndNothingIsRemoved()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Context.InvestmentTransactions.Add(Trade(fixture.Listing.Id));
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<AssetReferenceConflictException>(() =>
            new AssetRepository(fixture.Context).Delete(fixture.Asset.Id, TestContext.Current.CancellationToken));

        Assert.Equal(AssetReferenceConflictReason.Transactions, error.Reason);
        Assert.True(await fixture.Context.Assets.AnyAsync(x => x.Id == fixture.Asset.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Listing_WithOnlyItsOwnPrices_IsDeletedWithThoseQuotes()
    {
        await using var fixture = await Fixture.CreateAsync();
        var symbol = fixture.Symbol;
        fixture.Context.PriceQuotes.AddRange(Quote(fixture.Listing.Id, symbol.Id, _now), Quote(fixture.Listing.Id, null, _now.AddDays(-1)));
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.True(await new AssetListingRepository(fixture.Context).Delete(fixture.Listing.Id, TestContext.Current.CancellationToken));

        Assert.False(await fixture.Context.AssetListings.AnyAsync(x => x.Id == fixture.Listing.Id, TestContext.Current.CancellationToken));
        Assert.False(await fixture.Context.PriceQuotes.AnyAsync(x => x.MarketDataSymbolId == symbol.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Listing_WhoseSourceIsQuotedOnAnotherListing_IsRefusedAsSavedPricesAndKept()
    {
        await using var fixture = await Fixture.CreateAsync();
        var other = new Asset { Name = "Other", Type = AssetType.Stock, Listings = [new() { Ticker = "OTHER", ExchangeMic = "XWAR", TradingCurrency = "PLN" }] };
        fixture.Context.Assets.Add(other);
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        fixture.Context.PriceQuotes.Add(Quote(other.Listings.Single().Id, fixture.Symbol.Id, _now));
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<AssetReferenceConflictException>(() =>
            new AssetListingRepository(fixture.Context).Delete(fixture.Listing.Id, TestContext.Current.CancellationToken));

        Assert.Equal(AssetReferenceConflictReason.SavedPrices, error.Reason);
        Assert.True(await fixture.Context.MarketDataSymbols.AnyAsync(x => x.Id == fixture.Symbol.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Source_WithAnyQuote_IsRefusedAsSavedPricesAndKept()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Context.PriceQuotes.Add(Quote(fixture.Listing.Id, fixture.Symbol.Id, _now));
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<AssetReferenceConflictException>(() =>
            new MarketDataSymbolRepository(fixture.Context).Delete(fixture.Symbol.Id, TestContext.Current.CancellationToken));

        Assert.Equal(AssetReferenceConflictReason.SavedPrices, error.Reason);
        Assert.True(await fixture.Context.MarketDataSymbols.AnyAsync(x => x.Id == fixture.Symbol.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Asset_WithOnlyItsOwnPriceHistory_IsDeleted()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Context.PriceQuotes.Add(Quote(fixture.Listing.Id, fixture.Symbol.Id, _now));
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.True(await new AssetRepository(fixture.Context).Delete(fixture.Asset.Id, TestContext.Current.CancellationToken));

        Assert.False(await fixture.Context.Assets.AnyAsync(x => x.Id == fixture.Asset.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveReplacement_DisablesReplacedSourceButKeepsItsQuotes()
    {
        await using var fixture = await Fixture.CreateAsync();
        var replaced = fixture.Symbol;
        fixture.Context.PriceQuotes.Add(Quote(fixture.Listing.Id, replaced.Id, _now));
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var replacement = new MarketDataSymbol
        {
            AssetListingId = fixture.Listing.Id,
            Provider = MarketDataProvider.TwelveData,
            Symbol = "NEW.XWAR",
            Currency = "PLN",
            IsPrimary = true,
            IsEnabled = true,
            LastValidatedAt = _now,
            LastSuccessfulPriceFetchAt = _now,
        };

        var saved = await new MarketDataSymbolRepository(fixture.Context).SaveReplacement(replacement, replaced.Id, TestContext.Current.CancellationToken);

        Assert.True(saved.Id > 0);
        var old = await fixture.Context.MarketDataSymbols.SingleAsync(x => x.Id == replaced.Id, TestContext.Current.CancellationToken);
        Assert.False(old.IsEnabled);
        Assert.False(old.IsPrimary);
        var fresh = await fixture.Context.MarketDataSymbols.SingleAsync(x => x.Id == saved.Id, TestContext.Current.CancellationToken);
        Assert.True(fresh.IsEnabled);
        Assert.True(fresh.IsPrimary);
        Assert.Equal("NEW.XWAR", fresh.Symbol);
        Assert.Equal(replaced.Id, (await fixture.Context.PriceQuotes.SingleAsync(TestContext.Current.CancellationToken)).MarketDataSymbolId);
    }

    [Fact]
    public async Task SaveReplacement_WhenAnotherReplacementAlreadyTookPrimary_DoesNotAddASecondOne()
    {
        await using var fixture = await Fixture.CreateAsync();
        var repository = new MarketDataSymbolRepository(fixture.Context);
        MarketDataSymbol Replacement(string symbol) => new()
        {
            AssetListingId = fixture.Listing.Id,
            Provider = MarketDataProvider.TwelveData,
            Symbol = symbol,
            Currency = "PLN",
            IsPrimary = true,
            IsEnabled = true
        };
        await repository.SaveReplacement(Replacement("FIRST"), fixture.Symbol.Id, TestContext.Current.CancellationToken);

        await repository.SaveReplacement(Replacement("SECOND"), fixture.Symbol.Id, TestContext.Current.CancellationToken);

        var primary = await fixture.Context.MarketDataSymbols.SingleAsync(x => x.IsPrimary, TestContext.Current.CancellationToken);
        Assert.Equal("FIRST", primary.Symbol);
    }

    [Fact]
    public async Task SaveReplacement_WhenTheReplacedSourceBecamePrimarySince_InheritsIt()
    {
        await using var fixture = await Fixture.CreateAsync();
        var replacement = new MarketDataSymbol { AssetListingId = fixture.Listing.Id, Provider = MarketDataProvider.TwelveData, Symbol = "NEW", Currency = "PLN", IsPrimary = false };

        var saved = await new MarketDataSymbolRepository(fixture.Context).SaveReplacement(replacement, fixture.Symbol.Id, TestContext.Current.CancellationToken);

        Assert.True(saved.IsPrimary);
    }

    [Fact]
    public async Task SaveReplacement_WhenTheReplacementBecamePrimarySince_KeepsItPrimary()
    {
        await using var fixture = await Fixture.CreateAsync();
        var replaced = new MarketDataSymbol { AssetListingId = fixture.Listing.Id, Provider = MarketDataProvider.TwelveData, Symbol = "OLD", Currency = "PLN" };
        fixture.Context.MarketDataSymbols.Add(replaced);
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var replacement = new MarketDataSymbol { Id = fixture.Symbol.Id, AssetListingId = fixture.Listing.Id, Symbol = "LNF.WAR", Currency = "PLN", IsPrimary = false, IsEnabled = true };

        var saved = await new MarketDataSymbolRepository(fixture.Context).SaveReplacement(replacement, replaced.Id, TestContext.Current.CancellationToken);

        Assert.True(saved.IsPrimary);
    }

    [Fact]
    public async Task SaveReplacement_WhenTheListingCurrencyChangedSince_IsRefusedAndKeepsTheSource()
    {
        await using var fixture = await Fixture.CreateAsync();
        var replacement = new MarketDataSymbol { AssetListingId = fixture.Listing.Id, Provider = MarketDataProvider.TwelveData, Symbol = "NEW", Currency = "EUR" };

        await Assert.ThrowsAsync<AssetChangeRefusedException>(() =>
            new MarketDataSymbolRepository(fixture.Context).SaveReplacement(replacement, fixture.Symbol.Id, TestContext.Current.CancellationToken));

        Assert.True((await fixture.Context.MarketDataSymbols.SingleAsync(x => x.Id == fixture.Symbol.Id, TestContext.Current.CancellationToken)).IsEnabled);
        Assert.False(await fixture.Context.MarketDataSymbols.AnyAsync(x => x.Symbol == "NEW", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveReplacement_SourceOfAnotherListing_IsRefusedAndWritesNothing()
    {
        await using var fixture = await Fixture.CreateAsync();
        var otherListing = new AssetListing { AssetId = fixture.Asset.Id, Ticker = "ELSE", ExchangeMic = "XWAR", TradingCurrency = "PLN" };
        var foreign = new MarketDataSymbol { Provider = MarketDataProvider.AlphaVantage, Symbol = "FOREIGN", Currency = "PLN", IsPrimary = true };
        otherListing.MarketDataSymbols.Add(foreign);
        fixture.Context.AssetListings.Add(otherListing);
        await fixture.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var replacement = new MarketDataSymbol { AssetListingId = fixture.Listing.Id, Provider = MarketDataProvider.TwelveData, Symbol = "NEW", IsEnabled = true };

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            new MarketDataSymbolRepository(fixture.Context).SaveReplacement(replacement, foreign.Id, TestContext.Current.CancellationToken));

        Assert.False(await fixture.Context.MarketDataSymbols.AnyAsync(x => x.Symbol == "NEW", TestContext.Current.CancellationToken));
        Assert.True((await fixture.Context.MarketDataSymbols.SingleAsync(x => x.Id == foreign.Id, TestContext.Current.CancellationToken)).IsEnabled);
    }

    [Theory]
    [InlineData("new symbol")]
    [InlineData("other listing")]
    [InlineData("replacement")]
    [InlineData("fetched after the edit was opened")]
    [InlineData("same source")]
    public async Task ChangingWhatASourceStandsFor_ForgetsThePeriodItAnsweredFor(string change)
    {
        await using var fixture = await Fixture.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var source = fixture.Symbol;
        var repository = new MarketDataSymbolRepository(fixture.Context);
        if (change != "fetched after the edit was opened")
            await repository.RecordPricesAsked(source.Id, new DateOnly(2026, 1, 5), _now, ct);
        else
            await fixture.Context.MarketDataSymbols.ExecuteUpdateAsync(
                x => x.SetProperty(s => s.PricesAskedFrom, new DateOnly(2026, 1, 5)).SetProperty(s => s.PricesAskedAt, _now), ct);
        MarketDataSymbol Edited(string symbol, long listingId) =>
            new() { Id = source.Id, AssetListingId = listingId, Provider = source.Provider, Symbol = symbol, Currency = "PLN", IsEnabled = true };

        switch (change)
        {
            case "other listing":
                await repository.Upsert(Edited(source.Symbol, fixture.Asset.Listings.Last().Id), ct);
                break;
            case "replacement":
                await repository.SaveReplacement(Edited("NEW.WAR", fixture.Listing.Id), source.Id, ct);
                break;
            case "same source":
                await repository.Update(Edited(source.Symbol, fixture.Listing.Id), ct);
                break;
            default:
                await repository.Update(Edited("NEW.WAR", fixture.Listing.Id), ct);
                break;
        }

        var saved = await fixture.Context.MarketDataSymbols.AsNoTracking().SingleAsync(x => x.Id == source.Id, ct);
        Assert.Equal(change == "same source" ? new DateOnly(2026, 1, 5) : null, saved.PricesAskedFrom);
        Assert.Equal(change == "same source" ? _now : null, saved.PricesAskedAt);
    }

    private static InvestmentTransaction Trade(long listingId) => new()
    {
        AssetListingId = listingId,
        UserId = 1,
        Type = InvestmentTransactionType.Buy,
        Quantity = 1m,
        UnitPrice = 10m,
        Currency = "PLN",
        TradeDate = new(2026, 10, 29),
        CreatedAt = _now,
        UpdatedAt = _now,
    };

    private static PriceQuote Quote(long listingId, long? symbolId, DateTimeOffset priceTime) => new()
    {
        AssetListingId = listingId,
        MarketDataSymbolId = symbolId,
        Provider = MarketDataProvider.AlphaVantage,
        QuoteType = PriceQuoteType.EndOfDay,
        Price = 10m,
        Currency = "PLN",
        PriceTime = priceTime,
        FetchedAt = _now,
    };

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        // Captured up front: deleting or adding listings later changes the asset's listing collection.
        private Fixture(SqliteConnection connection, AppDbContext context, Asset asset, AssetListing listing, MarketDataSymbol symbol)
        {
            _connection = connection;
            Context = context;
            Asset = asset;
            Listing = listing;
            Symbol = symbol;
        }

        public AppDbContext Context { get; }
        public Asset Asset { get; }
        public AssetListing Listing { get; }
        public MarketDataSymbol Symbol { get; }

        public static async Task<Fixture> CreateAsync(bool hasSiblingListing = true)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var context = new ReferenceContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            // Most tests delete a listing that has a sibling, so the last-listing guard is not what they exercise.
            var listings = new List<AssetListing>
            {
                new()
                {
                    Ticker = "LNF",
                    ExchangeMic = "XWAR",
                    TradingCurrency = "PLN",
                    MarketDataSymbols = [new MarketDataSymbol { Provider = MarketDataProvider.AlphaVantage, Symbol = "LNF.WAR", Currency = "PLN", IsPrimary = true }],
                },
            };
            if (hasSiblingListing)
                listings.Add(new AssetListing { Ticker = "LNF2", ExchangeMic = "XWAR", TradingCurrency = "PLN" });
            var asset = new Asset { Name = "Lunafold", Type = AssetType.Stock, Listings = listings };
            context.Assets.Add(asset);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            var listing = asset.Listings.First();
            return new Fixture(connection, context, asset, listing, listing.MarketDataSymbols.Single());
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    // SQLite cannot store DateTimeOffset natively; the production providers can.
    private sealed class ReferenceContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            var converter = new ValueConverter<DateTimeOffset, long>(x => x.UtcTicks, x => new DateTimeOffset(x, TimeSpan.Zero));
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(x => x.GetProperties())
                .Where(x => x.ClrType == typeof(DateTimeOffset) || x.ClrType == typeof(DateTimeOffset?)))
                property.SetValueConverter(converter);
        }
    }
}