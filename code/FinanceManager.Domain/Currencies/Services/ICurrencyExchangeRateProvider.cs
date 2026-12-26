using FinanceManager.Domain.Currencies.Entities;

namespace FinanceManager.Domain.Currencies.Services;

public interface ICurrencyExchangeRateProvider
{
    /// <summary>Non-secret settings that affect rate availability, captured for the request.</summary>
    string MissCacheSettings => string.Empty;

    /// <summary>Whether a missing configuration prevents this provider from ruling out a rate for the pair.</summary>
    bool BlocksMissConfirmation(Currency from, Currency to) => false;

    /// <summary>Whether a range costs this provider one request per day, so only the days still needed should be asked for.</summary>
    bool RequestsEachDaySeparately => false;

    /// <summary>Whether the provider's calendar rules out a rate on this day, so asking for it is pointless.</summary>
    bool NeverPublishesOn(DateTime date) => false;

    Task<CurrencyExchangeRateProviderResult> GetExchangeRateAsync(Currency fromCurrency, Currency toCurrency, DateTime date);
    Task<CurrencyExchangeRateProviderResult> GetExchangeRateAsync(Currency fromCurrency, Currency toCurrency, DateTime date, CancellationToken cancellationToken);
    Task<List<(DateTime Date, CurrencyExchangeRateProviderResult Result)>> GetExchangeRateAsync(Currency fromCurrency, Currency toCurrency, DateTime dateStart, DateTime dateEnd);
    Task<List<(DateTime Date, CurrencyExchangeRateProviderResult Result)>> GetExchangeRateAsync(Currency fromCurrency, Currency toCurrency, DateTime dateStart, DateTime dateEnd, CancellationToken cancellationToken);
}