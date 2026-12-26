using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;

namespace FinanceManager.Tests.Unit.Application.Services;

/// <summary>A rate provider whose answer the test decides. <typeparamref name="TName"/> makes two of them different providers.</summary>
internal sealed class FakeRateProvider<TName> : ICurrencyExchangeRateProvider
{
    public List<(string From, string To, DateTime Start, DateTime End)> Requests { get; } = [];

    public Func<DateTime, CurrencyExchangeRateProviderResult> Answer { get; set; } =
        _ => new(CurrencyExchangeRateProviderStatus.NotFound);

    /// <summary>Whether the given request, counted from one, never gets an answer.</summary>
    public Func<int, bool> Hangs { get; set; } = _ => false;

    public bool RequestsEachDaySeparately { get; set; }

    /// <summary>How long an answer takes.</summary>
    public TimeSpan Delay { get; set; }

    public Task<CurrencyExchangeRateProviderResult> GetExchangeRateAsync(Currency fromCurrency, Currency toCurrency, DateTime date) =>
        GetExchangeRateAsync(fromCurrency, toCurrency, date, CancellationToken.None);

    public async Task<CurrencyExchangeRateProviderResult> GetExchangeRateAsync(Currency fromCurrency, Currency toCurrency, DateTime date, CancellationToken cancellationToken) =>
        (await GetExchangeRateAsync(fromCurrency, toCurrency, date, date, cancellationToken))[0].Result;

    public Task<List<(DateTime Date, CurrencyExchangeRateProviderResult Result)>> GetExchangeRateAsync(
        Currency fromCurrency, Currency toCurrency, DateTime dateStart, DateTime dateEnd) =>
        GetExchangeRateAsync(fromCurrency, toCurrency, dateStart, dateEnd, CancellationToken.None);

    public async Task<List<(DateTime Date, CurrencyExchangeRateProviderResult Result)>> GetExchangeRateAsync(
        Currency fromCurrency, Currency toCurrency, DateTime dateStart, DateTime dateEnd, CancellationToken cancellationToken)
    {
        Requests.Add((fromCurrency.ShortName, toCurrency.ShortName, dateStart, dateEnd));
        if (Hangs(Requests.Count)) await Task.Delay(Timeout.Infinite, cancellationToken);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
        return [.. Enumerable.Range(0, (dateEnd - dateStart).Days + 1).Select(day => (dateStart.AddDays(day), Answer(dateStart.AddDays(day))))];
    }
}