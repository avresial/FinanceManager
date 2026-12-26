using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using System.Diagnostics;

namespace FinanceManager.Tests.Unit.Application.Services;

/// <summary>Range lookups with a time limit, through the same chain of sources as the application registers.</summary>
[Trait("Category", "Unit")]
public sealed class ExchangeRateLookupLimitTests : IDisposable
{
    private static readonly DateTime _start = new(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddDays(4);
    private static readonly Currency _pln = DefaultCurrency.PLN;
    private static readonly Currency _usd = DefaultCurrency.USD;
    private static readonly Currency _eur = new(2, "EUR", "€");

    private readonly TestClock _clock = new();
    private readonly MemoryCache _cache;
    private readonly AppDbContext _context;
    private readonly ExchangeRateRepository _repository;
    private readonly FakeRateProvider<First> _first = new();
    private readonly FakeRateProvider<Second> _second = new();

    public ExchangeRateLookupLimitTests()
    {
        _cache = new(new MemoryCacheOptions { Clock = _clock });
        _context = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        _repository = new(_context);
    }

    public void Dispose()
    {
        _context.Dispose();
        _cache.Dispose();
    }

    [Fact]
    public async Task ProvidersThatDoNotAnswer_LeaveTheStoredRatesCarriedForward_WithinTheLimitOverAllCurrencies()
    {
        await _repository.Add("USD", "PLN", _start.AddDays(1), 4m, TestContext.Current.CancellationToken);
        await _repository.Add("EUR", "PLN", _start, 5m, TestContext.Current.CancellationToken);
        _first.Hangs = _second.Hangs = _ => true;
        var limit = new ExchangeRateLookupLimit(TimeSpan.FromSeconds(1));
        var watch = Stopwatch.StartNew();

        var usd = await LoadAsync(_usd, limit);
        var eur = await LoadAsync(_eur, limit);

        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5));
        Assert.Equal((4m, false), (usd[_end], usd.ContainsKey(_start)));
        Assert.Equal((5m, 5m), (eur[_start], eur[_end]));
        // Neither is waited for a second time.
        Assert.Equal((1, 1), (_first.Requests.Count, _second.Requests.Count));
    }

    [Fact]
    public async Task AProviderThatDoesNotAnswer_LeavesTimeForTheNext()
    {
        _first.Hangs = _ => true;
        _second.Answer = _ => Rate(4m);

        var rates = await LoadAsync(_usd);

        Assert.Equal(5, rates.Count);
        Assert.All(rates.Values, rate => Assert.Equal(4m, rate));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedLookup_IsNotRepeatedForThreeMinutes_ThenRecovers(bool hangs)
    {
        if (hangs) _first.Hangs = _ => true;
        else _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Failed);
        Assert.Empty(await LoadAsync(_usd));

        _first.Hangs = _ => false;
        _first.Answer = _ => Rate(4m);
        _first.Requests.Clear();
        _clock.UtcNow += TimeSpan.FromMinutes(2);
        Assert.Empty(await LoadAsync(_usd));
        Assert.Empty(_first.Requests);

        _clock.UtcNow += TimeSpan.FromMinutes(2);
        Assert.Equal(5, (await LoadAsync(_usd)).Count);
        Assert.Single(_first.Requests);
    }

    [Fact]
    public async Task ARateStoredWhileTheFailureIsRemembered_IsFound()
    {
        _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Failed);
        Assert.Empty(await LoadAsync(_usd));

        await _repository.Add("USD", "PLN", _start, 4m, TestContext.Current.CancellationToken);

        Assert.Equal(4m, (await LoadAsync(_usd))[_end]);
    }

    [Fact]
    public async Task AFailure_CountsForItsOwnPairOnly_AndNotForLookupsWithoutALimit()
    {
        _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Failed);
        await LoadAsync(_usd);
        _first.Answer = _ => Rate(4m);

        Assert.Equal(5, (await LoadAsync(_eur)).Count);
        Assert.Equal(5, (await CurrencyRateSeries.LoadAsync(CreateService(), _usd, _pln, _start, _end, TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task ASlowProvider_IsAskedForTheNewestRatesFirst_AndFinishesOnTheNextLoad()
    {
        var start = _end.AddDays(-99);
        _first.Answer = _ => Rate(4m);
        _first.Hangs = request => request == 2;

        var partial = await LoadAsync(_usd, start: start);
        var complete = await LoadAsync(_usd, start: start);

        Assert.True(partial.ContainsKey(_end));
        Assert.False(partial.ContainsKey(start));
        Assert.Equal(100, complete.Count);
        Assert.Equal(start, _first.Requests[^1].Start);
    }

    [Fact]
    public async Task ACancelledRequest_IsCancelledAndRememberedAsNoFailure()
    {
        using var cancellation = new CancellationTokenSource();
        _first.Answer = _ => Rate(4m);
        _first.Hangs = request =>
        {
            if (request == 1) cancellation.Cancel();
            return request == 1;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CurrencyRateSeries.LoadAsync(
            CreateService(), _usd, _pln, _start, _end, cancellation.Token, limit: new(TimeSpan.FromSeconds(30))));

        Assert.Equal(5, (await LoadAsync(_usd)).Count);
    }

    // A new service each time, as each request has its own; only the cache and the database are shared.
    private Task<Dictionary<DateTime, decimal>> LoadAsync(Currency from, ExchangeRateLookupLimit? limit = null, DateTime? start = null) =>
        CurrencyRateSeries.LoadAsync(
            CreateService(), from, _pln, start ?? _start, _end, TestContext.Current.CancellationToken,
            fillBeforeFirstRate: false, limit ?? new(TimeSpan.FromSeconds(1)));

    private CurrencyExchangeService CreateService() => new(new CachedCurrencyExchangeRateSource(new StoredCurrencyExchangeRateSource(_repository,
        new ConfirmedMissCurrencyExchangeRateSource(new CurrencyExchangeRateProviderSource([_first, _second], new(_cache)), _cache, _repository, new([_first, _second]))), _cache));

    private static CurrencyExchangeRateProviderResult Rate(decimal value) => new(CurrencyExchangeRateProviderStatus.Success, value);

    private sealed class First;

    private sealed class Second;

    private sealed class TestClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }
}