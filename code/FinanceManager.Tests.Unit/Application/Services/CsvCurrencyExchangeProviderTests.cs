using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace FinanceManager.Tests.Unit.Application.Services;

[Trait("Category", "Unit")]
public sealed class CsvCurrencyExchangeProviderTests : IDisposable
{
    private static readonly Currency _usd = DefaultCurrency.USD;
    private static readonly Currency _pln = new(2, "PLN", "zł");

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private readonly CsvCurrencyExchangeProvider _provider;

    public CsvCurrencyExchangeProviderTests()
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "usdpln_d.csv"), """
            Date,Close
            2025-12-19,5
            2025-12-23,4
            """);

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["CurrencyExchangeRates:CsvDirectory"] = _directory.FullName }).Build();
        _provider = new(configuration, NullLogger<CsvCurrencyExchangeProvider>.Instance);
    }

    [Theory]
    [InlineData(2025, 12, 21, 5)] // Sunday
    [InlineData(2025, 12, 23, 4)] // Exact date
    [InlineData(2025, 12, 28, 4)] // Christmas closure through Sunday
    [InlineData(2025, 12, 29, null)] // First day beyond the limit
    [InlineData(2025, 12, 18, null)] // Before the first row
    [InlineData(2026, 6, 1, null)] // Months after the last row
    public async Task GetExchangeRateAsync_LimitsEarlierRowsForBothDirections(int year, int month, int day, int? expected)
    {
        var date = new DateTime(year, month, day, 23, 59, 0, DateTimeKind.Utc);
        var direct = await _provider.GetExchangeRateAsync(_usd, _pln, date);
        var inverse = await _provider.GetExchangeRateAsync(_pln, _usd, date);

        if (expected is int rate)
        {
            Assert.Equal(new(CurrencyExchangeRateProviderStatus.Success, rate), direct);
            Assert.Equal(new(CurrencyExchangeRateProviderStatus.Success, 1m / rate), inverse);
        }
        else
        {
            Assert.Equal(new(CurrencyExchangeRateProviderStatus.NotFound), direct);
            Assert.Equal(new(CurrencyExchangeRateProviderStatus.NotFound), inverse);
        }
    }

    [Fact]
    public async Task GetExchangeRateAsync_RangeStopsCarryingRatesAfterFiveDays()
    {
        var lastEligible = new DateTime(2025, 12, 28, 0, 0, 0, DateTimeKind.Utc);
        var firstIneligible = lastEligible.AddDays(1);

        var rates = await _provider.GetExchangeRateAsync(_usd, _pln, lastEligible, firstIneligible);

        Assert.Collection(rates,
            day => Assert.Equal((lastEligible, new CurrencyExchangeRateProviderResult(CurrencyExchangeRateProviderStatus.Success, 4m)), day),
            day => Assert.Equal((firstIneligible, new CurrencyExchangeRateProviderResult(CurrencyExchangeRateProviderStatus.NotFound)), day));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}