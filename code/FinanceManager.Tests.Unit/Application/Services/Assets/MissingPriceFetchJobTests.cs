using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Features.Assets.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

[Trait("Category", "Unit")]
public sealed class MissingPriceFetchJobTests : IAsyncDisposable
{
    private const MarketDataProvider _chosen = MarketDataProvider.Eodhd;
    private static readonly DateOnly _month = PreviousMonth();
    private static readonly DateOnly[] _days = [.. Enumerable.Range(7, 14).Select(day => _month.AddDays(day))
        .Where(day => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).Take(4)];

    private readonly FakeSource _source = new();
    private readonly PriceUpdateTurn _turn = new();
    private readonly ServiceProvider _services;
    private readonly CancellationTokenSource _server = new();
    private readonly List<Task> _workers = [];
    private bool _sourceEnabled = true;
    private Func<Task> _beforeConfig = () => Task.CompletedTask;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public MissingPriceFetchJobTests()
    {
        var root = new InMemoryDatabaseRoot();
        var name = Guid.NewGuid().ToString();
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(x => x.GetOrAdd(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Currency(1, "USD", "$"));
        var config = new Mock<IExternalServiceConfigService>();
        config.Setup(x => x.GetServiceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await _beforeConfig();
                return new ExternalServiceConfiguration { IsEnabled = _sourceEnabled, ApiKey = "invented-key" };
            });
        _services = new ServiceCollection()
            .AddLogging()
            .AddMemoryCache()
            .AddScoped(_ => new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name, root).Options))
            .AddScoped<IMissingPriceRepository, MissingPriceRepository>()
            .AddScoped<IAssetListingRepository, AssetListingRepository>()
            .AddScoped<IMarketDataSymbolRepository, MarketDataSymbolRepository>()
            .AddScoped<IPriceQuoteRepository, PriceQuoteRepository>()
            .AddScoped<MissingPriceService>()
            .AddScoped<IPriceQuoteIngestionService, PriceQuoteIngestionService>()
            .AddSingleton<IStockPriceSource>(_source)
            .AddSingleton(currencies.Object)
            .AddSingleton(config.Object)
            .BuildServiceProvider();
    }

    [Fact]
    public async Task Run_AsksOncePerListingAndCountsFilledAndStillMissingDays()
    {
        var ids = await Seed(2);
        _source.Answer = (_, day) => day != _days[1];
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal(MissingPriceFetchState.Completed, status.State);
        Assert.Equal((2, 2), (status.TotalListings, status.DoneListings));
        Assert.Equal((8, 8, 6, 2, 0), (status.TotalDays, status.DoneDays, status.FilledDays, status.StillMissingDays, status.FailedDays));
        Assert.Empty(status.Problems);
        Assert.Null(status.Message);
        Assert.NotNull(status.FinishedAt);
        Assert.Equal(2, _source.Requests.Count);
        Assert.All(_source.Requests, request => Assert.Equal((_chosen, _days[0]), (request.Provider, request.From)));
        Assert.Equal(_days.Where(day => day != _days[1]), await SavedDays(ids[0]));

        await using var scope = _services.CreateAsyncScope();
        var symbol = await scope.ServiceProvider.GetRequiredService<AppDbContext>().MarketDataSymbols.FirstAsync(Ct);
        Assert.Equal(_days[0], symbol.PricesAskedFrom);
        Assert.Null(symbol.LastError);
    }

    [Fact]
    public async Task Run_SkipsPricedClosedAndAcceptedDaysAndKeepsTheirPrices()
    {
        var ids = await Seed(1);
        await Change(db =>
        {
            db.PriceQuotes.AddRange(Quote(ids[0], _days[0], MarketDataProvider.Manual, PriceQuoteType.Manual), Quote(ids[0], _days[1], MarketDataProvider.TwelveData));
            db.ExchangePriceClosures.Add(new("XTST", _days[2]));
        });
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal((1, 1), (status.TotalDays, status.FilledDays));
        var saved = await Saved(ids[0]);
        Assert.Equal([(_days[0], MarketDataProvider.Manual, 5m), (_days[1], MarketDataProvider.TwelveData, 5m), (_days[3], _chosen, 42m)], saved);

        await Change(db =>
        {
            db.PriceQuotes.RemoveRange(db.PriceQuotes);
            db.AcceptedPriceDays.AddRange(_days.Select(day => new AcceptedPriceDay(ids[0], day)));
        });
        Assert.Contains("no missing price", (await job.StartAsync(Request(ids), Ct)).Refusal);
    }

    [Fact]
    public async Task ManualPriceSavedDuringTheRequest_StillCounts()
    {
        var ids = await Seed(1);
        _source.BeforeAnswer = _ => Change(db => db.PriceQuotes.Add(Quote(ids[0], _days[0], MarketDataProvider.Manual, PriceQuoteType.Manual)));
        var job = StartServer();

        await Finish(job, await Start(job, ids));

        await using var scope = _services.CreateAsyncScope();
        var quotes = await scope.ServiceProvider.GetRequiredService<IPriceQuoteRepository>().GetRange(ids[0], At(_days[0]), At(_days[0]), Ct);
        Assert.Equal(5m, Assert.Single(quotes.BestPerDay()).Value.Price);
    }

    [Fact]
    public async Task DaysPricedAfterTheStart_AreNotAskedFor()
    {
        var ids = await Seed(2);
        _source.BeforeAnswer = _ => Change(db => db.PriceQuotes.AddRange(
            _days.Select(day => Quote(ids[1], day, MarketDataProvider.Manual, PriceQuoteType.Manual))));
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Single(_source.Requests);
        Assert.Equal(8, status.FilledDays);
    }

    [Fact]
    public async Task OnlyTheChosenDaysAreFilled()
    {
        var ids = await Seed(1);
        var job = StartServer();

        await Finish(job, await Start(job, ids, [_days[2]]));

        Assert.Equal([_days[2]], await SavedDays(ids[0]));
    }

    [Fact]
    public async Task DailyLimit_EndsTheRunAndTheNextRunAsksOnlyForTheRest()
    {
        var ids = await Seed(3);
        _source.Refuse = call => call > 1 ? StockPriceSeries.RateLimited(null) : null;
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal(MissingPriceFetchState.EndedEarly, status.State);
        Assert.Contains("limit of Eodhd", status.Message);
        Assert.Equal((12, 4, 4), (status.TotalDays, status.DoneDays, status.FilledDays));
        Assert.Equal(2, _source.Requests.Count);

        _source.Refuse = _ => null;
        status = await Finish(job, await Start(job, ids));
        Assert.Equal((MissingPriceFetchState.Completed, 8, 8), (status.State, status.TotalDays, status.FilledDays));
    }

    [Fact]
    public async Task ShortLimit_IsWaitedForAndDoesNotMarkTheSymbolAsFailed()
    {
        var ids = await Seed(2);
        _source.Refuse = call => call == 2 ? StockPriceSeries.RateLimited(TimeSpan.FromMilliseconds(20)) : null;
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal((MissingPriceFetchState.Completed, 8), (status.State, status.FilledDays));
        Assert.Equal(3, _source.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyALimitPerRequest_SlowsDownTheRestOfTheRun(bool keepPace)
    {
        var ids = await Seed(5);
        await Change(db => db.MarketDataSymbols.RemoveRange(db.MarketDataSymbols.Where(symbol => symbol.AssetListingId == ids[3])));
        var wait = TimeSpan.FromSeconds(1);
        _source.Refuse = call => call == 1 ? StockPriceSeries.RateLimited(wait, keepPace) : null;
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal((16, 4), (status.FilledDays, status.FailedDays));
        var seconds = (status.FinishedAt!.Value - status.StartedAt).TotalSeconds;
        // One wait for the limit, then a pause after each listing that sent a request.
        if (keepPace) Assert.InRange(seconds, 3.9, 4.9);
        else Assert.InRange(seconds, 0.9, 3.5);
    }

    [Fact]
    public async Task LimitMetByARegularUpdate_DoesNotMakeTheRunSkipTheSymbol()
    {
        var ids = await Seed(1);
        _source.Refuse = _ => StockPriceSeries.RateLimited(TimeSpan.FromMinutes(1));
        await using (var scope = _services.CreateAsyncScope())
        {
            var listing = await scope.ServiceProvider.GetRequiredService<IAssetListingRepository>().Get(ids[0], Ct);
            var ingestion = scope.ServiceProvider.GetRequiredService<IPriceQuoteIngestionService>();
            await ingestion.FetchAndStoreAsync(listing!, At(_days[0]).UtcDateTime, At(_days[3]).UtcDateTime, Ct);
        }

        Assert.Single(_source.Requests);
        _source.Refuse = _ => null;
        var job = StartServer();
        Assert.Equal(4, (await Finish(job, await Start(job, ids))).FilledDays);
    }

    [Fact]
    public async Task DaysBeforeTheHistoryOfTheSource_AreNotRememberedAsAnswered()
    {
        var ids = await Seed(1);
        var historyStart = _days[0].AddDays(10);
        _source.Answer = (_, day) => day >= historyStart;
        var job = StartServer();

        Assert.Equal(4, (await Finish(job, await Start(job, ids))).StillMissingDays);

        await using var scope = _services.CreateAsyncScope();
        Assert.Equal(historyStart, (await scope.ServiceProvider.GetRequiredService<AppDbContext>().MarketDataSymbols.SingleAsync(Ct)).PricesAskedFrom);
    }

    [Fact]
    public async Task SourceThatRefusesEverySymbol_EndsTheRun()
    {
        var ids = await Seed(25);
        _source.Refuse = _ => StockPriceSeries.Rejected;
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal((MissingPriceFetchState.EndedEarly, 20), (status.State, status.DoneListings));
        Assert.Contains("refused 20 symbols", status.Message);
    }

    [Fact]
    public async Task ShortLimitThatNeverEnds_EndsTheRun()
    {
        var ids = await Seed(1);
        _source.Refuse = _ => StockPriceSeries.RateLimited(TimeSpan.FromMilliseconds(5));
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal(MissingPriceFetchState.EndedEarly, status.State);
        Assert.Equal(4, _source.Requests.Count);
    }

    [Fact]
    public async Task Stop_EndsAWaitForTheLimitAtOnce()
    {
        var ids = await Seed(2);
        _source.Refuse = call => call == 2 ? StockPriceSeries.RateLimited(TimeSpan.FromHours(1)) : null;
        var job = StartServer();
        var started = await Start(job, ids);
        await Until(() => job.Current!.State == MissingPriceFetchState.Waiting);
        Assert.NotNull(job.Current!.WaitingUntil);
        Assert.Contains("limit", job.Current.Message);

        var status = await job.StopAsync(started.Id, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal((MissingPriceFetchState.Stopped, 4), (status!.State, status.FilledDays));
        Assert.Null(status.WaitingUntil);
    }

    [Fact]
    public async Task Stop_CancelsTheRequestAndKeepsSavedPrices()
    {
        var ids = await Seed(3);
        _source.BeforeAnswer = ct => _source.Requests.Count == 2 ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var job = StartServer();
        var started = await Start(job, ids);
        await Until(() => _source.Requests.Count == 2);

        Assert.Null(await job.StopAsync(Guid.NewGuid(), Ct));
        var status = await job.StopAsync(started.Id, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal((MissingPriceFetchState.Stopped, 4, 4), (status!.State, status.DoneDays, status.FilledDays));
        Assert.Equal(_days, await SavedDays(ids[0]));
        Assert.Empty(await SavedDays(ids[1]));
        Assert.Equal(status.FinishedAt, (await job.StopAsync(started.Id, Ct))!.FinishedAt);
        await Finish(job, await Start(job, [ids[2]]));
    }

    [Fact]
    public async Task SecondStart_IsRefusedWhileARunIsActive()
    {
        var ids = await Seed(2);
        _source.BeforeAnswer = ct => Task.Delay(Timeout.Infinite, ct);
        var job = StartServer();

        // Both are held after the first check for an active run, and only one may start.
        TaskCompletionSource bothChecked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = 0;
        _beforeConfig = () =>
        {
            if (Interlocked.Increment(ref waiting) == 2) bothChecked.SetResult();
            return bothChecked.Task;
        };
        var starts = await Task.WhenAll(job.StartAsync(Request(ids), Ct), job.StartAsync(Request(ids), Ct));
        var refused = Assert.Single(starts, start => start.IsBusy);
        Assert.Contains("already being fetched", refused.Refusal);
        Assert.Single(starts, start => start.Status is not null);
        Assert.True((await job.StartAsync(Request(ids), Ct)).IsBusy);
    }

    [Fact]
    public async Task OneFailingSymbol_IsReportedAndTheRunGoesOn()
    {
        var ids = await Seed(3);
        _source.Refuse = call => call == 2 ? StockPriceSeries.Failed : null;
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal((MissingPriceFetchState.Completed, 8, 4), (status.State, status.FilledDays, status.FailedDays));
        Assert.Equal(new("The source did not answer.", 4), Assert.Single(status.Problems));

        // The existing pause of 15 minutes after a failure holds for the next run too.
        status = await Finish(job, await Start(job, ids));
        Assert.Contains("15 minutes", Assert.Single(status.Problems).Reason);
        Assert.Equal(3, _source.Requests.Count);
    }

    [Fact]
    public async Task SourceThatBreaksDownHalfway_EndsTheRunAfterFiveFailures()
    {
        var ids = await Seed(20);
        _source.Refuse = call => call > 10 ? StockPriceSeries.Failed : null;
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal(MissingPriceFetchState.EndedEarly, status.State);
        Assert.Equal((40, 20, 80), (status.FilledDays, status.FailedDays, status.TotalDays));
        Assert.Equal(15, _source.Requests.Count);
    }

    [Fact]
    public async Task RefusedSymbols_DoNotEndTheRun()
    {
        var ids = await Seed(7);
        _source.Refuse = call => call <= 6 ? StockPriceSeries.Rejected : null;
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal((MissingPriceFetchState.Completed, 4, 24), (status.State, status.FilledDays, status.FailedDays));
    }

    [Fact]
    public async Task ListingWithoutSymbolAtTheSource_IsReportedWithoutARequest()
    {
        var ids = await Seed(2);
        await Change(db => db.MarketDataSymbols.First(symbol => symbol.AssetListingId == ids[0]).Provider = MarketDataProvider.TwelveData);
        var job = StartServer();

        var status = await Finish(job, await Start(job, ids));

        Assert.Equal((4, 4), (status.FilledDays, status.FailedDays));
        Assert.Contains("no enabled symbol", Assert.Single(status.Problems).Reason);
        Assert.Single(_source.Requests);
    }

    [Fact]
    public async Task Restart_ForgetsTheRunAndANewOneAsksOnlyForMissingDays()
    {
        var ids = await Seed(2);
        _source.BeforeAnswer = ct => _source.Requests.Count == 2 ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var before = StartServer();
        await Start(before, ids);
        await Until(() => _source.Requests.Count == 2);
        await StopServer();
        Assert.Equal(MissingPriceFetchState.Stopped, before.Current!.State);

        _source.BeforeAnswer = _ => Task.CompletedTask;
        var after = CreateJob();
        Assert.Null(after.Current);
        using var server = new CancellationTokenSource();
        var worker = after.WorkAsync(server.Token);
        var status = await Finish(after, await Start(after, ids));
        Assert.Equal((MissingPriceFetchState.Completed, 4, 4), (status.State, status.TotalDays, status.FilledDays));
        await server.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker);
    }

    [Fact]
    public async Task RegularPriceUpdate_GoesBeforeTheNextListing()
    {
        var ids = await Seed(2);
        var updateEnds = new TaskCompletionSource();
        Task? update = null;
        _source.BeforeAnswer = _ =>
        {
            update ??= _turn.RunAsync(() => updateEnds.Task, CancellationToken.None);
            return Task.CompletedTask;
        };
        var job = StartServer();
        var started = await Start(job, ids);
        await Until(() => job.Current is { State: MissingPriceFetchState.Waiting, DoneListings: 1 });
        Assert.Contains("regular price update", job.Current!.Message);

        updateEnds.SetResult();
        var status = await Finish(job, started);
        await update!;
        Assert.Equal((MissingPriceFetchState.Completed, 8), (status.State, status.FilledDays));
    }

    [Fact]
    public async Task InvalidRequests_AreRefusedWithAReason()
    {
        var ids = await Seed(1);
        var job = CreateJob();
        var tooMany = Enumerable.Range(1, MissingPriceFetchRequest.MaxListings + 1).Select(id => (long)id).ToArray();

        await Refused(Request(ids) with { Month = _month.AddDays(1) }, "first day");
        await Refused(Request(ids) with { Month = _month.AddMonths(3) }, "current or a past month");
        await Refused(Request([]), "between 1 and 5000");
        await Refused(Request(null!), "between 1 and 5000");
        await Refused(Request(tooMany), "between 1 and 5000");
        await Refused(Request([0]), "between 1 and 5000");
        await Refused(Request(ids, []), "days of the requested month");
        await Refused(Request(ids, [_month.AddDays(-1)]), "days of the requested month");
        await Refused(Request(ids) with { Provider = MarketDataProvider.Manual }, "cannot be asked");
        await Refused(Request(ids) with { Provider = (MarketDataProvider)99 }, "cannot be asked");
        await Refused(Request([ids[0] + 1000]), "no missing price");
        _sourceEnabled = false;
        await Refused(Request(ids), "switched off");
        Assert.Null(job.Current);

        async Task Refused(MissingPriceFetchRequest request, string reason)
        {
            var start = await job.StartAsync(request, Ct);
            Assert.False(start.IsBusy);
            Assert.Contains(reason, start.Refusal);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopServer();
        await _services.DisposeAsync();
        _server.Dispose();
    }

    private MissingPriceFetchJob CreateJob() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), _turn, TimeProvider.System, NullLogger<MissingPriceFetchJob>.Instance);

    private MissingPriceFetchJob StartServer()
    {
        var job = CreateJob();
        _workers.Add(job.WorkAsync(_server.Token));
        return job;
    }

    private async Task StopServer()
    {
        await _server.CancelAsync();
        foreach (var worker in _workers) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker);
        _workers.Clear();
    }

    private static MissingPriceFetchRequest Request(long[] ids, DateOnly[]? days = null) => new(_month, _chosen, ids, days);

    private static async Task<MissingPriceFetchStatus> Start(MissingPriceFetchJob job, long[] ids, DateOnly[]? days = null)
    {
        var start = await job.StartAsync(Request(ids, days), Ct);
        Assert.Null(start.Refusal);
        return start.Status!;
    }

    private static async Task<MissingPriceFetchStatus> Finish(MissingPriceFetchJob job, MissingPriceFetchStatus started)
    {
        await Until(() => job.Current is { FinishedAt: not null });
        Assert.Equal(started.Id, job.Current!.Id);
        return job.Current;
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }

    /// <summary>Invented listings that are held only on the four days, so exactly those days are missing.</summary>
    private async Task<long[]> Seed(int count)
    {
        var listings = Enumerable.Range(1, count).Select(number => new AssetListing
        {
            Ticker = $"TEST{number}",
            ExchangeMic = "XTST",
            TradingCurrency = "USD",
            Asset = new() { Name = $"Invented fund {number}" },
            MarketDataSymbols = [new() { Provider = _chosen, Symbol = $"TEST{number}" }]
        }).ToList();
        await Change(db =>
        {
            db.AssetListings.AddRange(listings);
            db.InvestmentTransactions.AddRange(listings.SelectMany(listing => _days.SelectMany(day => new[]
            {
                Trade(listing, day, InvestmentTransactionType.Buy),
                Trade(listing, day.AddDays(1), InvestmentTransactionType.Sell)
            })));
        });
        return [.. listings.Select(listing => listing.Id)];
    }

    private async Task Change(Action<AppDbContext> change)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        change(db);
        await db.SaveChangesAsync(Ct);
    }

    private async Task<List<(DateOnly, MarketDataProvider, decimal)>> Saved(long listingId)
    {
        await using var scope = _services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().PriceQuotes.Where(quote => quote.AssetListingId == listingId)
            .OrderBy(quote => quote.PriceTime).ToListAsync(Ct))
            .Select(quote => (DateOnly.FromDateTime(quote.PriceTime.UtcDateTime), quote.Provider, quote.Price)).ToList();
    }

    private async Task<IEnumerable<DateOnly>> SavedDays(long listingId) => (await Saved(listingId)).Select(quote => quote.Item1);

    private static InvestmentTransaction Trade(AssetListing listing, DateOnly day, InvestmentTransactionType type) =>
        new() { AssetListing = listing, UserId = 1, Type = type, TradeDate = day, Quantity = 1, Currency = "USD" };

    private static PriceQuote Quote(long listingId, DateOnly day, MarketDataProvider provider, PriceQuoteType type = PriceQuoteType.EndOfDay) =>
        new() { AssetListingId = listingId, Provider = provider, QuoteType = type, Price = 5m, Currency = "USD", PriceTime = At(day) };

    private static DateTimeOffset At(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    private static DateOnly PreviousMonth()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
    }

    private sealed class FakeSource : IStockPriceSource
    {
        public string Name => "Fake";
        public bool SupportsProviderSelection => true;
        public List<(MarketDataProvider Provider, string Symbol, DateOnly From)> Requests { get; } = [];
        public Func<string, DateOnly, bool> Answer { get; set; } = (_, _) => true;
        public Func<int, StockPriceSeries?> Refuse { get; set; } = _ => null;
        public Func<CancellationToken, Task> BeforeAnswer { get; set; } = _ => Task.CompletedTask;

        public int GetPriority(MarketDataProvider provider) => provider is MarketDataProvider.Eodhd or MarketDataProvider.TwelveData ? 1 : int.MaxValue;

        public Task<IReadOnlyList<StockPrice>> GetDailySeries(string symbol, string isin, DateTime start, DateTime end, Currency currency, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public async Task<StockPriceSeries> ReadDailySeries(
            MarketDataProvider provider, string symbol, string isin, DateTime start, DateTime end, Currency currency, CancellationToken ct = default)
        {
            Requests.Add((provider, symbol, DateOnly.FromDateTime(start)));
            await BeforeAnswer(ct);
            if (Refuse(Requests.Count) is StockPriceSeries refusal) return refusal;

            return StockPriceSeries.Ok([.. Enumerable.Range(0, (end - start).Days + 1).Select(offset => start.AddDays(offset))
                .Where(day => Answer(symbol, DateOnly.FromDateTime(day)))
                .Select(day => new StockPrice { Isin = isin, Currency = currency, Date = day, PricePerUnit = 42m })]);
        }
    }
}