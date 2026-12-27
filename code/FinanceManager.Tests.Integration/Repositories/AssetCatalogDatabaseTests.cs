using FinanceManager.Api.Features.Assets.Controllers;
using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Features.Assets.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>What only a real database can show about the asset catalog: its foreign keys, its delete order and its answer to two changes at once.</summary>
[Trait("Category", "Integration")]
public sealed class AssetCatalogDatabaseTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);

    private DbContextOptions<AppDbContext> _options = null!;
    private bool _isPostgres;
    private int _assets;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task CatalogChanges_HoldOnARealDatabase(string provider)
    {
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(Ct), $"Docker is required for the {provider} asset test.");
        var containerName = $"fm-asset-catalog-{Guid.NewGuid():N}";
        try
        {
            _isPostgres = provider == "PostgreSql";
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (_isPostgres) builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, Ct));
            else builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, Ct));
            _options = builder.Options;
            await using (AppDbContext context = new(_options))
                await context.Database.EnsureCreatedAsync(Ct);

            await LateReference_IsNamedByItsForeignKey(AssetReferenceConflictReason.Transactions, (asset, _) => Trade(asset.Listings[0].Id));
            await LateReference_IsNamedByItsForeignKey(AssetReferenceConflictReason.Dividends, (asset, _) => Dividend(asset.Listings[0].Id));
            await LateReference_IsNamedByItsForeignKey(AssetReferenceConflictReason.SavedPrices,
                (asset, other) => Quote(other.Listings[0].Id, asset.Listings[0].MarketDataSymbols[0]));
            await AssetWithItsOwnHistory_IsDeleted();
            await ListingWithItsOwnHistory_IsDeleted();
            await Replacement_IsCommittedAndKeepsOldQuotes();
            await Replacement_RejectsLateQuotesAndPreservesOverlappingHistory();
            await QuoteSave_HoldsSourceLockUntilSaving();
            await SymbolChangedInPlace_RejectsLateQuotes();
            await FailedQuoteSave_LeavesNothingForALaterSave();
            await TwoListingDeletesAtOnce_LeaveOneListing();
            await TwoReplacementsAtOnce_LeaveOnePrimary("A", "B");
            await TwoReplacementsAtOnce_LeaveOnePrimary("SAME", "SAME");
            await SourceSwitchedOffDuringThePriceCheck_IsSwitchedOnAgain();
            await SymbolTakenDuringThePriceCheck_IsRefused();
            await AssetDeleteThatMeetsAListingDelete_IsRefused();
            await ManualPrices_WinOverMarketPrices_AndAreSavedInBulk();
            await ManualPriceSavedByTwoAtOnce_IsRefusedForOne();
            await BatchRead_PicksTheSamePriceAsTheSingleRead();
            await PortfolioPricing_UsesTheSameStatementCountForTwoAndFortyListings();
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }

    // Several sources price the same days: two enabled ones, a switched-off one, and a manual price on top.
    private async Task BatchRead_PicksTheSamePriceAsTheSingleRead()
    {
        var listing = (await AddAsset()).Listings[0];
        var first = listing.MarketDataSymbols[0];
        MarketDataSymbol second = new() { AssetListingId = listing.Id, Provider = MarketDataProvider.Stooq, Symbol = $"{first.Symbol}.SECOND", Currency = "EUR" };
        MarketDataSymbol replaced = new() { AssetListingId = listing.Id, Provider = MarketDataProvider.Finnhub, Symbol = $"{first.Symbol}.OLD", Currency = "EUR", IsEnabled = false };
        await Save(second);
        await Save(replaced);
        var start = _now.AddDays(-30);
        // Saved in this order: the switched-off source first, so the lowest id alone would not give the answer.
        foreach (var (day, symbol) in new (int, MarketDataSymbolDto?)[]
        {
            (0, replaced.ToDto()), (0, second.ToDto()), (0, first),
            (1, null), (1, first), (1, second.ToDto()),
            (2, replaced.ToDto()), (2, null),
            (3, first), (3, second.ToDto()),
        })
        {
            var quote = Quote(listing.Id, symbol ?? first);
            quote.PriceTime = start.AddDays(day);
            if (symbol is null) quote.MarketDataSymbolId = null;
            await Save(quote);
        }

        var manual = Quote(listing.Id, first);
        manual.PriceTime = start.AddDays(3);
        manual.Provider = MarketDataProvider.Manual;
        manual.QuoteType = PriceQuoteType.Manual;
        manual.MarketDataSymbolId = null;
        await Save(manual);

        await using AppDbContext reading = new(_options);
        PriceQuoteRepository prices = new(reading);
        var batch = await prices.GetRangeBestFirst([listing.Id], start, start.AddDays(4), Ct);
        var withSources = await prices.GetRangeBestFirstWithSources([listing.Id], start, start.AddDays(4), Ct);
        var daily = withSources.BestPerDay();

        for (var day = 0; day <= 4; day++)
        {
            var single = await prices.GetLatestOnOrBefore(listing.Id, start.AddDays(day), cancellationToken: Ct);
            var latest = await prices.GetLatestOnOrBefore([listing.Id, -1], start.AddDays(day), Ct);
            Assert.Equal(single!.Id, batch.First(quote => quote.PriceTime <= start.AddDays(day)).Id);
            Assert.Equal(single.Id, Assert.Single(latest).Value.Id);
            if (day < 4)
                Assert.Equal(single.Id, daily[start.AddDays(day).UtcDateTime.Date].Id);
        }

        Assert.Equal(second.Id, batch.First(quote => quote.PriceTime == start).MarketDataSymbolId);
        Assert.Equal(manual.Id, batch[0].Id);
    }

    private async Task PortfolioPricing_UsesTheSameStatementCountForTwoAndFortyListings()
    {
        var ids = new List<long>();
        for (var i = 0; i < 20; i++)
        {
            var asset = await AddAsset();
            ids.AddRange(asset.Listings.Select(listing => listing.Id));
        }

        var counts = new List<(int Point, int WarmPoint, int Native, int Converted)>();
        foreach (var size in new[] { 2, ids.Count })
        {
            var selection = ids.Take(size).ToArray();
            var commands = 0;
            var options = new DbContextOptionsBuilder<AppDbContext>(_options)
                .LogTo(_ => commands++, [RelationalEventId.CommandExecuted]).Options;
            await using AppDbContext reading = new(options);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            IInvestmentPriceProvider prices = new InvestmentPriceProvider(new AssetListingRepository(reading), new PriceQuoteRepository(reading),
                new Mock<IPriceQuoteIngestionService>(MockBehavior.Strict).Object, Mock.Of<ICurrencyRepository>(),
                Mock.Of<ICurrencyExchangeService>(), cache, NullLogger<InvestmentPriceProvider>.Instance);
            var day = _now.UtcDateTime;
            var currency = new Currency(2, "EUR", "€");

            var point = await prices.GetPricesPerUnitAsync(selection, currency, day, allowUsdFallback: true, Ct);
            var pointCommands = commands;
            var warm = await prices.GetPricesPerUnitAsync(selection, currency, day, allowUsdFallback: true, Ct);
            var warmCommands = commands - pointCommands;
            commands = 0;
            var native = await prices.GetNativePriceSeriesAsync(selection, day, day, Ct);
            var nativeCommands = commands;
            commands = 0;
            cache.Compact(1);
            var converted = await prices.GetPricePerUnitSeriesAsync(selection, currency, day, day, Ct);
            counts.Add((pointCommands, warmCommands, nativeCommands, commands));

            Assert.Equal(selection, point.Keys);
            Assert.Equal(point, warm);
            Assert.All(native.Values, series => Assert.Equal(PriceQuoteType.Manual, Assert.Single(series).Value.QuoteType));
            Assert.All(converted.Values, series => Assert.Equal(10m, Assert.Single(series).Value));
        }

        Assert.All(counts, count => Assert.Equal((1, 0, 3, 4), count));
    }

    // The reference is saved after the check for references and before the delete.
    private async Task LateReference_IsNamedByItsForeignKey(AssetReferenceConflictReason expected, Func<Seeded, Seeded, object> reference)
    {
        var asset = await AddAsset();
        var other = await AddAsset();
        await using var context = CreateContext(() => Save(reference(asset, other)));

        var error = await Assert.ThrowsAsync<AssetReferenceConflictException>(() => new AssetRepository(context).Delete(asset.Id, Ct));

        Assert.Equal(expected, error.Reason);
        await using AppDbContext reading = new(_options);
        Assert.Equal(2, await reading.AssetListings.CountAsync(x => x.AssetId == asset.Id, Ct));
    }

    private async Task AssetWithItsOwnHistory_IsDeleted()
    {
        var asset = await AddAsset();
        await using (AppDbContext context = new(_options))
            Assert.True(await new AssetRepository(context).Delete(asset.Id, Ct));

        await using AppDbContext reading = new(_options);
        Assert.False(await reading.Assets.AnyAsync(x => x.Id == asset.Id, Ct));
        await AssertListingIsGone(reading, asset.Listings[0].Id);
        await AssertListingIsGone(reading, asset.Listings[1].Id);
    }

    private async Task ListingWithItsOwnHistory_IsDeleted()
    {
        var asset = await AddAsset();
        await using (AppDbContext context = new(_options))
            Assert.True(await new AssetListingRepository(context).Delete(asset.Listings[0].Id, Ct));

        await using AppDbContext reading = new(_options);
        await AssertListingIsGone(reading, asset.Listings[0].Id);
        Assert.Equal(2, await reading.PriceQuotes.CountAsync(x => x.AssetListingId == asset.Listings[1].Id, Ct));
    }

    private static async Task AssertListingIsGone(AppDbContext reading, long listingId)
    {
        Assert.False(await reading.AssetListings.AnyAsync(x => x.Id == listingId, Ct));
        Assert.False(await reading.MarketDataSymbols.AnyAsync(x => x.AssetListingId == listingId, Ct));
        Assert.False(await reading.PriceQuotes.AnyAsync(x => x.AssetListingId == listingId, Ct));
    }

    private async Task Replacement_IsCommittedAndKeepsOldQuotes()
    {
        var listing = (await AddAsset()).Listings[0];
        var old = listing.MarketDataSymbols[0];
        await using (AppDbContext context = new(_options))
            Assert.IsType<OkObjectResult>(await Replace(context, listing.Id, old.Id, $"{old.Symbol}.NEW"));

        await using AppDbContext reading = new(_options);
        var sources = await reading.MarketDataSymbols.Where(x => x.AssetListingId == listing.Id).ToListAsync(Ct);
        Assert.Equal(2, sources.Count);
        Assert.True(sources.Single(x => x.Symbol == $"{old.Symbol}.NEW") is { IsPrimary: true, IsEnabled: true });
        Assert.True(sources.Single(x => x.Id == old.Id) is { IsPrimary: false, IsEnabled: false });
        Assert.Equal(1, await reading.PriceQuotes.CountAsync(x => x.MarketDataSymbolId == old.Id, Ct));
    }

    private async Task Replacement_RejectsLateQuotesAndPreservesOverlappingHistory()
    {
        var listing = (await AddAsset()).Listings[0];
        var old = listing.MarketDataSymbols[0];
        var day = DateOnly.FromDateTime(_now.UtcDateTime);
        await using AppDbContext fetching = new(_options);
        var prices = new PriceQuoteRepository(fetching);
        var symbols = new MarketDataSymbolRepository(fetching);
        var staleListing = (await new AssetListingRepository(fetching).Get(listing.Id, Ct))!;
        var source = new Mock<IStockPriceSource>();
        var currency = new Currency(1, "EUR", "€");
        TaskCompletionSource providerCalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<StockPrice>> providerResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Setup(x => x.GetDailySeries(old.Symbol, string.Empty, It.IsAny<DateTime>(), It.IsAny<DateTime>(), currency, Ct))
            .Returns(() =>
            {
                providerCalled.SetResult();
                return providerResult.Task.WaitAsync(Ct);
            });
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(x => x.GetOrAdd("EUR", "EUR", Ct)).ReturnsAsync(currency);
        var config = new Mock<IExternalServiceConfigService>();
        config.Setup(x => x.GetServiceAsync(old.Provider.ToString(), Ct))
            .ReturnsAsync(new ExternalServiceConfiguration { IsEnabled = true });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var ingestion = new PriceQuoteIngestionService(symbols, prices, source.Object, currencies.Object, config.Object,
            NullLogger<PriceQuoteIngestionService>.Instance, cache);
        var update = ingestion.FetchAndStoreAsync(staleListing, _now.UtcDateTime, _now.UtcDateTime.AddDays(14), Ct);
        try
        {
            await Task.WhenAny(providerCalled.Task, update);
            Assert.True(providerCalled.Task.IsCompletedSuccessfully);
            await using AppDbContext replacing = new(_options);
            Assert.IsType<OkObjectResult>(await Replace(replacing, listing.Id, old.Id, $"{old.Symbol}.NEW"));
        }
        finally
        {
            providerResult.SetResult(
                [
                    new() { Date = _now.UtcDateTime, PricePerUnit = 999m, Isin = "TEST", Currency = currency },
                    new() { Date = _now.UtcDateTime.AddDays(3), PricePerUnit = 998m, Isin = "TEST", Currency = currency }
                ]);
            await update;
        }

        var kept = Assert.Single(await prices.GetRange(listing.Id, _now, _now.AddDays(3), Ct), x => x.MarketDataSymbolId == old.Id);
        Assert.Equal(10m, kept.Price);
        var active = Assert.Single(await symbols.GetByListing(listing.Id, Ct), x => x.IsEnabled);
        var updated = Quote(listing.Id, active.ToDto());
        updated.Price = 15m;
        await prices.UpsertFetched(active, [updated], Ct);
        var refreshed = Quote(listing.Id, active.ToDto());
        refreshed.Price = 16m;
        await prices.UpsertFetched(active, [refreshed], Ct);

        var saved = await prices.GetRange(listing.Id, _now, _now.AddDays(3), Ct);
        Assert.Equal(3, saved.Count);
        Assert.Equal(10m, Assert.Single(saved, x => x.MarketDataSymbolId == old.Id).Price);
        Assert.Equal(16m, Assert.Single(saved, x => x.MarketDataSymbolId == active.Id).Price);
        Assert.True((await prices.GetLatestOnOrBefore(listing.Id, _now, cancellationToken: Ct))!.IsManual());
        Assert.True(saved.BestPerDay()[_now.Date].IsManual());

        Assert.True(await prices.DeleteManual(listing.Id, day, Ct));
        Assert.Equal(active.Id, (await prices.GetLatestOnOrBefore(listing.Id, _now, cancellationToken: Ct))!.MarketDataSymbolId);
        Assert.Equal(active.Id, (await prices.GetRange(listing.Id, _now, _now, Ct)).BestPerDay()[_now.Date].MarketDataSymbolId);
    }

    private async Task QuoteSave_HoldsSourceLockUntilSaving()
    {
        var listing = (await AddAsset()).Listings[0];
        var source = listing.MarketDataSymbols[0];
        var unrelated = (await AddAsset()).Listings[0];
        await using var fetching = CreateContext(async () =>
        {
            await using AppDbContext replacing = new(_options);
            await replacing.Database.OpenConnectionAsync(Ct);
            if (_isPostgres)
                await replacing.Database.ExecuteSqlRawAsync("SET lock_timeout = '250ms'", Ct);
            else
                await replacing.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 250", Ct);

            // Replacement needs this same write before it can commit. A separate enabled-source
            // read would let this write through on PostgreSQL while the price is still being saved.
            // EF Core wraps the lock timeout as a transient failure.
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => replacing.MarketDataSymbols
                .Where(x => x.Id == source.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsEnabled, false), Ct));
            if (_isPostgres)
                Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(error.GetBaseException()).SqlState);
            else
                Assert.Equal(1222, Assert.IsType<SqlException>(error.GetBaseException()).Number);

            var unrelatedQuote = Quote(unrelated.Id, unrelated.MarketDataSymbols[0]);
            unrelatedQuote.PriceTime = _now.AddDays(-1);
            Assert.Single(await new PriceQuoteRepository(replacing).UpsertFetched(Source(unrelated.MarketDataSymbols[0]), [unrelatedQuote], Ct));
        });

        var quote = Quote(listing.Id, source);
        quote.PriceTime = _now.AddDays(-1);
        Assert.Single(await new PriceQuoteRepository(fetching).UpsertFetched(Source(source), [quote], Ct));
    }

    // The row keeps its id, provider and listing and stays enabled, so only its symbol tells that the prices are another instrument's.
    private async Task SymbolChangedInPlace_RejectsLateQuotes()
    {
        var listing = (await AddAsset()).Listings[0];
        var source = listing.MarketDataSymbols[0];
        await using (AppDbContext editing = new(_options))
        {
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var edited = (await new MarketDataSymbolRepository(editing).Get(source.Id, Ct))!.ToDto();
            edited.Symbol = $"{source.Symbol}.EDITED";
            Assert.IsType<NoContentResult>(await CreateController(editing).UpdateSymbol(source.Id, edited, cache, Ct));
        }
        var late = Quote(listing.Id, source);
        late.Price = 999m;
        await using AppDbContext context = new(_options);
        PriceQuoteRepository prices = new(context);

        Assert.Empty(await prices.UpsertFetched(Source(source), [late], Ct));

        Assert.DoesNotContain(await prices.GetRange(listing.Id, _now, _now, Ct), x => x.Price == 999m);
    }

    private async Task FailedQuoteSave_LeavesNothingForALaterSave()
    {
        var listing = (await AddAsset()).Listings[0];
        var source = listing.MarketDataSymbols[0];
        var quote = Quote(listing.Id, source);
        quote.PriceTime = _now.AddDays(-1);
        await using var context = CreateContext(() => throw new TimeoutException());

        await Assert.ThrowsAsync<TimeoutException>(() => new PriceQuoteRepository(context).UpsertFetched(Source(source), [quote], Ct));

        Assert.Empty(context.ChangeTracker.Entries());
    }

    private async Task TwoListingDeletesAtOnce_LeaveOneListing()
    {
        var asset = await AddAsset();

        await Collide(
            context => CreateController(context).DeleteListing(asset.Listings[0].Id, Ct),
            context => CreateController(context).DeleteListing(asset.Listings[1].Id, Ct));

        await using AppDbContext reading = new(_options);
        Assert.Equal(1, await reading.AssetListings.CountAsync(x => x.AssetId == asset.Id, Ct));
    }

    private async Task TwoReplacementsAtOnce_LeaveOnePrimary(string symbol, string otherSymbol)
    {
        var listing = (await AddAsset()).Listings[0];
        var old = listing.MarketDataSymbols[0];

        await Collide(
            context => Replace(context, listing.Id, old.Id, $"{old.Symbol}.{symbol}"),
            context => Replace(context, listing.Id, old.Id, $"{old.Symbol}.{otherSymbol}"));

        await using AppDbContext reading = new(_options);
        var sources = await reading.MarketDataSymbols.Where(x => x.AssetListingId == listing.Id).ToListAsync(Ct);
        Assert.Equal(2, sources.Count);
        Assert.Single(sources, x => x.IsPrimary && x.IsEnabled);
        Assert.False(sources.Single(x => x.Id == old.Id).IsEnabled);
    }

    // The other source becomes the new one, while another administrator switches it off.
    private async Task SourceSwitchedOffDuringThePriceCheck_IsSwitchedOnAgain()
    {
        var listing = (await AddAsset()).Listings[0];
        var old = listing.MarketDataSymbols[0];
        MarketDataSymbol other = new() { AssetListingId = listing.Id, Provider = old.Provider, Symbol = $"{old.Symbol}.OTHER", Currency = "EUR" };
        await Save(other);
        await using AppDbContext context = new(_options);

        var result = await Replace(context, listing.Id, old.Id, other.Symbol, async () =>
        {
            await using AppDbContext otherContext = new(_options);
            (await otherContext.MarketDataSymbols.SingleAsync(x => x.Id == other.Id, Ct)).IsEnabled = false;
            await otherContext.SaveChangesAsync(Ct);
        });

        Assert.IsType<OkObjectResult>(result);
        await using AppDbContext reading = new(_options);
        Assert.True(await reading.MarketDataSymbols.SingleAsync(x => x.Id == other.Id, Ct) is { IsPrimary: true, IsEnabled: true });
        Assert.False((await reading.MarketDataSymbols.SingleAsync(x => x.Id == old.Id, Ct)).IsEnabled);
    }

    private async Task SymbolTakenDuringThePriceCheck_IsRefused()
    {
        var asset = await AddAsset();
        var old = asset.Listings[0].MarketDataSymbols[0];
        var symbol = $"{old.Symbol}.TAKEN";
        await using AppDbContext context = new(_options);

        AssertRefused(await Replace(context, asset.Listings[0].Id, old.Id, symbol,
            () => Save(new MarketDataSymbol { AssetListingId = asset.Listings[1].Id, Provider = old.Provider, Symbol = symbol, Currency = "EUR" })));

        await using AppDbContext reading = new(_options);
        Assert.True(await reading.MarketDataSymbols.SingleAsync(x => x.AssetListingId == asset.Listings[0].Id, Ct) is { IsPrimary: true, IsEnabled: true });
    }

    private async Task AssetDeleteThatMeetsAListingDelete_IsRefused()
    {
        var asset = await AddAsset();
        await using var context = CreateContext(async () =>
        {
            await using AppDbContext other = new(_options);
            Assert.IsType<NoContentResult>(await CreateController(other).DeleteListing(asset.Listings[0].Id, Ct));
        });

        AssertRefused(await CreateController(context).DeleteAsset(asset.Id, Ct));

        await using AppDbContext reading = new(_options);
        Assert.Equal(1, await reading.AssetListings.CountAsync(x => x.AssetId == asset.Id, Ct));
    }

    private async Task ManualPrices_WinOverMarketPrices_AndAreSavedInBulk()
    {
        // Each listing already has a market price on this day.
        var listing = (await AddAsset()).Listings[0];
        var day = DateOnly.FromDateTime(_now.UtcDateTime);
        await using AppDbContext context = new(_options);
        PriceQuoteRepository prices = new(context);
        await prices.DeleteManual(listing.Id, day, Ct);
        var quotes = Enumerable.Range(0, 4000).Select(i => Quote(listing.Id, null)).ToList();
        for (var i = 0; i < quotes.Count; i++)
            (quotes[i].PriceTime, quotes[i].Price) = (_now.AddDays(-i), 20m);

        await prices.UpsertRange(quotes, Ct);
        await using (AppDbContext updating = new(_options))
            await new PriceQuoteRepository(updating).UpsertFetched(Source(listing.MarketDataSymbols[0]), [Quote(listing.Id, listing.MarketDataSymbols[0])], Ct);

        Assert.Equal(20m, (await prices.GetLatestOnOrBefore(listing.Id, _now, cancellationToken: Ct))!.Price);
        Assert.True(await prices.DeleteManual(listing.Id, day, Ct));
        Assert.False(await prices.DeleteManual(listing.Id, day, Ct));
        Assert.Equal(10m, (await prices.GetLatestOnOrBefore(listing.Id, _now, cancellationToken: Ct))!.Price);
        Assert.Equal(3999, await context.PriceQuotes.CountAsync(x => x.AssetListingId == listing.Id && x.QuoteType == PriceQuoteType.Manual, Ct));
    }

    private async Task ManualPriceSavedByTwoAtOnce_IsRefusedForOne()
    {
        var listing = (await AddAsset()).Listings[0];
        PriceQuote NewPrice()
        {
            var quote = Quote(listing.Id, null);
            quote.PriceTime = _now.AddDays(-30);
            return quote;
        }
        await using var context = CreateContext(() => Save(NewPrice()));

        await Assert.ThrowsAsync<AssetChangeRefusedException>(() => new PriceQuoteRepository(context).UpsertRange([NewPrice()], Ct));
    }

    private static void AssertRefused(IActionResult result)
    {
        var refused = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, refused.StatusCode);
        Assert.Equal("concurrent-change", Assert.IsType<ProblemDetails>(refused.Value).Extensions["reason"]);
    }

    // Both changes have read before either is saved: one succeeds, and the other gets a 409 with a stable reason.
    private async Task Collide(Func<AppDbContext, Task<IActionResult>> change, Func<AppDbContext, Task<IActionResult>> otherChange)
    {
        Task<IActionResult>? other = null;
        TaskCompletionSource otherHasRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var otherContext = CreateContext(() =>
        {
            otherHasRead.TrySetResult();
            return Task.CompletedTask;
        });
        await using var context = CreateContext(async () =>
        {
            other = Task.Run(() => otherChange(otherContext), Ct);
            // PostgreSQL lets the other change finish. SQL Server makes both wait for what the other has read, until it sees the deadlock.
            await (_isPostgres ? (Task)other : Task.WhenAny(otherHasRead.Task, other));
        });
        IActionResult[] results = [await change(context), await other!];

        AssertRefused(Assert.Single(results, x => x is ObjectResult { StatusCode: StatusCodes.Status409Conflict }));
        Assert.Single(results, x => x is NoContentResult or OkObjectResult);
    }

    private static AssetController CreateController(AppDbContext context) => new(new AssetRepository(context), new AssetListingRepository(context),
        new MarketDataSymbolRepository(context), Mock.Of<ICurrencyRepository>());

    private static async Task<IActionResult> Replace(AppDbContext context, long listingId, long replacedId, string symbol, Func<Task>? duringPriceCheck = null)
    {
        var resolver = new Mock<IMarketDataSymbolResolver>();
        resolver.SetupGet(x => x.Provider).Returns(MarketDataProvider.AlphaVantage);
        resolver.Setup(x => x.ValidateAsync(It.IsAny<MarketDataSymbolResolution>(), It.IsAny<CancellationToken>())).Returns(async () =>
        {
            if (duringPriceCheck is not null) await duringPriceCheck();
            return true;
        });
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new IncompleteAssetQueueService(new AssetRepository(context), new AssetListingRepository(context),
            new MarketDataSymbolRepository(context), [resolver.Object], cache);
        return await new IncompleteAssetsController(service)
            .SaveSymbol(listingId, new() { Provider = MarketDataProvider.AlphaVantage, Symbol = symbol }, replacedId, Ct);
    }

    // Two listings, each with a primary source, one price from that source and one price entered by hand.
    private async Task<Seeded> AddAsset()
    {
        var number = ++_assets;
        var asset = new Asset
        {
            Name = $"Inkfen Water {number}",
            Type = AssetType.Stock,
            Listings = [.. new[] { "A", "B" }.Select(x => new AssetListing
            {
                Ticker = $"INK{number}{x}",
                ExchangeMic = "XINK",
                ExchangeName = "Ink Exchange",
                TradingCurrency = "EUR",
                MarketDataSymbols = [new() { Provider = MarketDataProvider.AlphaVantage, Symbol = $"INK{number}{x}", Currency = "EUR", IsPrimary = true }]
            })]
        };
        await Save(asset);
        var listings = asset.Listings.ToList();
        foreach (var listing in listings)
        {
            await Save(Quote(listing.Id, listing.MarketDataSymbols.Single().ToDto()));
            await Save(Quote(listing.Id, null));
        }
        return new(asset.Id, [.. listings.Select(x => x.ToDto())]);
    }

    private async Task Save(object entity)
    {
        await using AppDbContext context = new(_options);
        context.Add(entity);
        await context.SaveChangesAsync(Ct);
    }

    private static InvestmentTransaction Trade(long listingId) => new()
    {
        AssetListingId = listingId,
        UserId = 1,
        Type = InvestmentTransactionType.Buy,
        Quantity = 1m,
        UnitPrice = 10m,
        Currency = "EUR",
        TradeDate = new(2026, 12, 17),
        CreatedAt = _now,
        UpdatedAt = _now
    };

    private static DividendPayment Dividend(long listingId) => new()
    {
        AssetListingId = listingId,
        UserId = 1,
        PaymentDate = new(2026, 12, 17),
        Amount = 1m,
        Currency = "EUR",
        CreatedAt = _now,
        UpdatedAt = _now
    };

    private static MarketDataSymbol Source(MarketDataSymbolDto source) => new()
    {
        Id = source.Id,
        AssetListingId = source.AssetListingId,
        Provider = source.Provider,
        Symbol = source.Symbol
    };

    private static PriceQuote Quote(long listingId, MarketDataSymbolDto? source) => new()
    {
        AssetListingId = listingId,
        MarketDataSymbolId = source?.Id,
        Provider = source?.Provider ?? MarketDataProvider.Manual,
        QuoteType = source is null ? PriceQuoteType.Manual : PriceQuoteType.EndOfDay,
        Price = 10m,
        Currency = "EUR",
        PriceTime = source is null || source.AssetListingId == listingId ? _now : _now.AddDays(-1),
        FetchedAt = _now
    };

    private AppDbContext CreateContext(Func<Task> beforeSaving) =>
        new(new DbContextOptionsBuilder<AppDbContext>(_options).AddInterceptors(new BeforeSaving(beforeSaving)).Options);

    private sealed record Seeded(long Id, IReadOnlyList<AssetListingDto> Listings);

    private sealed class BeforeSaving(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}