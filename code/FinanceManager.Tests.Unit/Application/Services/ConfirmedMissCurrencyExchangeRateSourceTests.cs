using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Trait("Category", "Unit")]
public sealed class ConfirmedMissCurrencyExchangeRateSourceTests : IDisposable
{
    private static readonly Currency _usd = DefaultCurrency.USD;
    private static readonly Currency _pln = new(2, "PLN", "zł");
    private static readonly DateTime _past = DateTime.SpecifyKind(new(2024, 1, 15), DateTimeKind.Utc);

    private readonly TestClock _clock = new();
    private readonly MemoryCache _cache;
    private readonly Mock<ICurrencyExchangeRateProvider> _provider = new();
    private readonly Mock<IExchangeRateRepository> _repository = new();
    private CurrencyExchangeRateProviderStatus _status = CurrencyExchangeRateProviderStatus.NotFound;

    public ConfirmedMissCurrencyExchangeRateSourceTests()
    {
        _cache = new(new MemoryCacheOptions { Clock = _clock });
        _provider.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new(_status));
        _provider.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime start, DateTime end, CancellationToken _) =>
                [.. Enumerable.Range(0, (end - start).Days + 1).Select(day => (start.AddDays(day), new CurrencyExchangeRateProviderResult(_status)))]);
        _repository.Setup(x => x.GetRange(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), default))
            .ReturnsAsync(new Dictionary<(string From, string To, DateTime Date), decimal>());
    }

    public void Dispose() => _cache.Dispose();

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task APastDayWithoutARate_IsNotRequestedAgainForADay(bool pointFirst, bool pointSecond)
    {
        await ReadAsync(_past, pointFirst);
        _provider.Invocations.Clear();

        _clock.UtcNow += TimeSpan.FromHours(23);
        await ReadAsync(_past, pointSecond);
        Assert.Equal(0, Requests);

        _clock.UtcNow += TimeSpan.FromHours(2);
        await ReadAsync(_past, pointSecond);
        Assert.Equal(1, Requests);
    }

    [Theory]
    [InlineData(CurrencyExchangeRateProviderStatus.Failed, true)]
    [InlineData(CurrencyExchangeRateProviderStatus.Failed, false)]
    [InlineData(CurrencyExchangeRateProviderStatus.NotYetPublished, true)]
    [InlineData(CurrencyExchangeRateProviderStatus.NotYetPublished, false)]
    public async Task AFailedOrUnpublishedRate_IsRequestedAgainAsBefore(CurrencyExchangeRateProviderStatus status, bool point)
    {
        _status = status;

        await AssertCurrentBehaviourAsync(_past, point);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TodayWithoutARate_IsRequestedAgainAsBefore(bool point) => await AssertCurrentBehaviourAsync(DateTime.UtcNow.Date, point);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARateStoredLater_IsFoundDespiteTheRememberedMiss(bool point)
    {
        await ReadAsync(_past, point);
        _repository.Setup(x => x.Get("USD", "PLN", _past, default)).ReturnsAsync(4m);
        _repository.Setup(x => x.GetRange("USD", "PLN", _past, _past, default))
            .ReturnsAsync(new Dictionary<(string From, string To, DateTime Date), decimal> { [("USD", "PLN", _past)] = 4m });

        Assert.Equal(4m, await ReadAsync(_past, point));
    }

    [Fact]
    public async Task AMiss_CountsOnlyForItsOwnDayAndPair()
    {
        await ReadAsync(_past, point: false);
        _provider.Invocations.Clear();

        await CreateSut().GetExchangeRateAsync(_usd, _pln, _past, _past.AddDays(1));
        await CreateSut().GetExchangeRateAsync(_pln, _usd, _past, _past);

        _provider.Verify(x => x.GetExchangeRateAsync(_usd, _pln, _past.AddDays(1), _past.AddDays(1), It.IsAny<CancellationToken>()), Times.Once);
        _provider.Verify(x => x.GetExchangeRateAsync(_pln, _usd, _past, _past, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(2, Requests);
    }

    // Single-day lookups remember any miss for 15 minutes, ranges none.
    private async Task AssertCurrentBehaviourAsync(DateTime date, bool point)
    {
        await ReadAsync(date, point);
        await ReadAsync(date, point);
        Assert.Equal(point ? 1 : 2, Requests);

        _provider.Invocations.Clear();
        _clock.UtcNow += TimeSpan.FromMinutes(16);
        await ReadAsync(date, point);
        Assert.Equal(1, Requests);
    }

    private int Requests => _provider.Invocations.Count(call => call.Method.Name == nameof(ICurrencyExchangeRateProvider.GetExchangeRateAsync));

    private async Task<decimal?> ReadAsync(DateTime date, bool point) => point
        ? await CreateSut().GetExchangeRateAsync(_usd, _pln, date)
        : Assert.Single(await CreateSut().GetExchangeRateAsync(_usd, _pln, date, date)).Value;

    // The same chain as the application registers.
    private CurrencyExchangeService CreateSut() => new(new CachedCurrencyExchangeRateSource(new StoredCurrencyExchangeRateSource(_repository.Object,
        new ConfirmedMissCurrencyExchangeRateSource(new CurrencyExchangeRateProviderSource([_provider.Object], new(_cache)), _cache, _repository.Object, new([_provider.Object]))), _cache));

    private sealed class TestClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }
}