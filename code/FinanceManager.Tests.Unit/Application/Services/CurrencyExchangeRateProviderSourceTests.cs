using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Trait("Category", "Unit")]
public sealed class CurrencyExchangeRateProviderSourceTests
{
    private static readonly Currency _usd = DefaultCurrency.USD;
    private static readonly Currency _pln = new(2, "PLN", "zł");
    private static readonly DateTime _friday = DateTime.SpecifyKind(new(2024, 6, 7), DateTimeKind.Utc);

    [Fact]
    public async Task ADayAProviderNeverPublishesOn_IsLeftToTheOthers()
    {
        var workingDays = WorkingDayProvider();
        var daily = DailyProvider();
        DateTime[] dates = [.. Enumerable.Range(0, 5).Select(day => _friday.AddDays(day))]; // Friday to Tuesday.

        var range = await ResolveAsync([workingDays.Object, daily.Object], dates, reuseCachedMisses: false);
        var point = await ResolveAsync([workingDays.Object, daily.Object], [_friday.AddDays(1)], reuseCachedMisses: true);

        Assert.Equal([4m, 5m, 5m, 4m, 4m], dates.Select(date => ((CurrencyExchangeRateResult.Success)range[date].Result).Value));
        Assert.Equal(new CurrencyExchangeRateResult.Success(5m), point[_friday.AddDays(1)].Result);
        workingDays.Verify(x => x.GetExchangeRateAsync(_usd, _pln, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        // The daily source answers one day per request, so it is not asked for the days that already have a rate.
        daily.Verify(x => x.GetExchangeRateAsync(_usd, _pln, It.Is<DateTime>(day => day.DayOfWeek != DayOfWeek.Saturday && day.DayOfWeek != DayOfWeek.Sunday), It.IsAny<CancellationToken>()), Times.Never);
        daily.Verify(x => x.GetExchangeRateAsync(_usd, _pln, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADayNoProviderPublishesOn_HasNoRateWithoutARequest(bool point)
    {
        var workingDays = WorkingDayProvider();

        var result = await ResolveAsync([workingDays.Object], [_friday.AddDays(1)], point);

        Assert.IsType<CurrencyExchangeRateResult.NotFound>(result[_friday.AddDays(1)].Result);
        Assert.DoesNotContain(workingDays.Invocations, call => call.Method.Name == nameof(ICurrencyExchangeRateProvider.GetExchangeRateAsync));
    }

    private static Task<IReadOnlyDictionary<DateTime, CurrencyExchangeRateResolution>> ResolveAsync(
        ICurrencyExchangeRateProvider[] providers, DateTime[] dates, bool reuseCachedMisses) =>
        new CurrencyExchangeRateProviderSource(providers, new(new MemoryCache(new MemoryCacheOptions()))).ResolveAsync(_usd, _pln, dates, reuseCachedMisses, TestContext.Current.CancellationToken);

    private static Mock<ICurrencyExchangeRateProvider> WorkingDayProvider()
    {
        Mock<ICurrencyExchangeRateProvider> provider = new();
        provider.Setup(x => x.NeverPublishesOn(It.IsAny<DateTime>())).Returns((DateTime day) => day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        provider.Setup(x => x.GetExchangeRateAsync(_usd, _pln, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime start, DateTime end, CancellationToken _) =>
                [.. Enumerable.Range(0, (end - start).Days + 1).Select(day => (start.AddDays(day), Rate(4m)))]);
        return provider;
    }

    private static Mock<ICurrencyExchangeRateProvider> DailyProvider()
    {
        Mock<ICurrencyExchangeRateProvider> provider = new();
        provider.Setup(x => x.RequestsEachDaySeparately).Returns(true);
        provider.Setup(x => x.GetExchangeRateAsync(_usd, _pln, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(Rate(5m));
        return provider;
    }

    private static CurrencyExchangeRateProviderResult Rate(decimal value) => new(CurrencyExchangeRateProviderStatus.Success, value);
}