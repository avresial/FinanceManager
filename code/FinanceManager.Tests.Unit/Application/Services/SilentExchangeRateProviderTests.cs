using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;

namespace FinanceManager.Tests.Unit.Application.Services;

/// <summary>Lookups without a time limit: a provider that stops answering is left out, one that keeps answering is not.</summary>
public class SilentExchangeRateProviderTests
{
    private static readonly Currency _usd = new(2, "USD", "$");
    private static readonly Currency _eur = new(3, "EUR", "€");
    private static readonly Currency _pln = new(1, "PLN", "zł");
    private static readonly DateTime _start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new();
    private readonly RecentProviderFailures _failures;
    private readonly FakeRateProvider<int> _first = new();
    private readonly FakeRateProvider<long> _second = new() { Answer = _ => new(CurrencyExchangeRateProviderStatus.Success, 4m) };

    public SilentExchangeRateProviderTests() => _failures = new(new MemoryCache(new MemoryCacheOptions { Clock = _clock }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASilentProvider_IsAskedOnceForAllWindowsPairsAndRequests(bool eachDaySeparately)
    {
        _first.RequestsEachDaySeparately = eachDaySeparately;
        _first.Hangs = _ => true;

        var usd = await Resolve(_usd, days: 400);
        var asked = _first.Requests.Count;
        var eur = await Resolve(_eur, days: 400);
        var point = await Resolve(_usd, days: 1, reuseCachedMisses: true);

        Assert.All(usd.Values.Concat(eur.Values).Concat(point.Values), r => Assert.IsType<CurrencyExchangeRateResult.Success>(r.Result));
        Assert.Equal(eachDaySeparately ? 60 : 1, asked);
        Assert.Equal(asked, _first.Requests.Count);
    }

    [Fact]
    public async Task ASilentProviderOnAPointLookup_IsNotAskedAgain()
    {
        _first.Hangs = _ => true;

        await Resolve(_usd, days: 1, reuseCachedMisses: true);
        await Resolve(_eur, days: 400);

        Assert.Single(_first.Requests);
    }

    [Fact]
    public async Task AProviderThatIsSilent_IsAskedAgainOnceTheFailureIsForgotten()
    {
        _first.Hangs = request => request == 1;
        _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Success, 3m);

        await Resolve(_usd, days: 10);
        _clock.UtcNow += RecentProviderFailures.Lifetime + TimeSpan.FromSeconds(1);
        var recovered = await Resolve(_usd, days: 10);

        Assert.All(recovered.Values, r => Assert.Equal(new CurrencyExchangeRateResult.Success(3m), r.Result));
    }

    [Fact]
    public async Task AProviderFailingEveryDay_IsNotAskedAgainForThatPairOnly()
    {
        _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Failed);

        await Resolve(_usd, days: 400);
        await Resolve(_usd, days: 400);
        Assert.Single(_first.Requests);

        await Resolve(_eur, days: 10);
        Assert.Equal(2, _first.Requests.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public async Task AFailingDayAmongWorkingOnes_DoesNotLeaveTheProviderOut(int days)
    {
        _first.Answer = date => date == _start
            ? new(CurrencyExchangeRateProviderStatus.Failed)
            : new(CurrencyExchangeRateProviderStatus.Success, 3m);

        await Resolve(_usd, days);
        await Resolve(_usd, days);

        Assert.Equal(2, _first.Requests.Count);
    }

    [Fact]
    public async Task ADayThatNeverAnswers_DoesNotCostTheAnsweredOnes()
    {
        _first.RequestsEachDaySeparately = true;
        _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Success, 3m);
        _first.Hangs = request => request == 1;

        var results = await Resolve(_usd, days: 10);
        await Resolve(_eur, days: 10);

        Assert.Equal(new CurrencyExchangeRateResult.Success(4m), results[_start].Result);
        Assert.Equal(9, results.Values.Count(r => r.Result == new CurrencyExchangeRateResult.Success(3m)));
        Assert.Equal(20, _first.Requests.Count);
    }

    [Fact]
    public async Task ASlowProviderThatKeepsAnswering_GetsAllTheTimeItNeeds()
    {
        _first.Delay = TimeSpan.FromMilliseconds(150);
        _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Success, 3m);

        // Seven windows take about twice the silence limit together.
        var results = await Resolve(_usd, days: 400, silenceLimit: TimeSpan.FromMilliseconds(500));

        Assert.All(results.Values, r => Assert.Equal(new CurrencyExchangeRateResult.Success(3m), r.Result));
        Assert.Empty(_second.Requests);
    }

    [Fact]
    public async Task ACancelledRequest_IsCancelledAndLeavesTheProviderIn()
    {
        using var cancellation = new CancellationTokenSource();
        _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Success, 3m);
        _first.Hangs = request =>
        {
            if (request == 1) cancellation.Cancel();
            return request == 1;
        };
        var source = new CurrencyExchangeRateProviderSource([_first, _second], _failures);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.ResolveAsync(_usd, _pln, [_start], reuseCachedMisses: false, cancellation.Token));

        Assert.All((await Resolve(_usd, days: 1)).Values, r => Assert.Equal(new CurrencyExchangeRateResult.Success(3m), r.Result));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailureReturnedAfterTheCallerCancelled_DoesNotLeaveTheProviderOut(bool point)
    {
        using var cancellation = new CancellationTokenSource();
        _first.Answer = _ =>
        {
            cancellation.Cancel();
            return new(CurrencyExchangeRateProviderStatus.Failed);
        };
        var source = new CurrencyExchangeRateProviderSource([_first, _second], _failures);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.ResolveAsync(_usd, _pln, [_start], reuseCachedMisses: point, cancellation.Token));

        _first.Answer = _ => new(CurrencyExchangeRateProviderStatus.Success, 3m);
        Assert.All((await Resolve(_eur, days: 1)).Values, r => Assert.Equal(new CurrencyExchangeRateResult.Success(3m), r.Result));
    }

    [Fact]
    public async Task ADayOutOfRange_IsNotCountedAsAFailedOne()
    {
        _first.Answer = date => new(date == _start
            ? CurrencyExchangeRateProviderStatus.OutOfRange
            : CurrencyExchangeRateProviderStatus.Failed);

        await Resolve(_usd, days: 2);
        await Resolve(_usd, days: 2);

        Assert.Equal(2, _first.Requests.Count);
    }

    private Task<IReadOnlyDictionary<DateTime, CurrencyExchangeRateResolution>> Resolve(
        Currency from, int days, bool reuseCachedMisses = false, TimeSpan? silenceLimit = null) =>
        new CurrencyExchangeRateProviderSource([_first, _second], _failures) { SilenceLimit = silenceLimit ?? TimeSpan.FromMilliseconds(200) }
            .ResolveAsync(from, _pln, [.. Enumerable.Range(0, days).Select(day => _start.AddDays(day))], reuseCachedMisses, TestContext.Current.CancellationToken)
            // A regression would wait forever for the silent provider.
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    private sealed class FakeClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }
}