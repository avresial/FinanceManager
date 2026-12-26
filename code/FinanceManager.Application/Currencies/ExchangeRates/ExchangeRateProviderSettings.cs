using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using System.Security.Cryptography;
using System.Text;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>One snapshot per request, shared by the dashboard and the rate lookup chain.</summary>
public sealed class ExchangeRateProviderSettings
{
    // Use exactly the provider instances whose settings were fingerprinted, including transient HTTP clients.
    public ExchangeRateProviderSettings(IEnumerable<ICurrencyExchangeRateProvider> providers)
    {
        Providers = providers.ToArray();
        Fingerprint = ComputeFingerprint(Providers);
    }

    internal IReadOnlyList<ICurrencyExchangeRateProvider> Providers { get; }

    public string Fingerprint { get; }

    internal bool CanConfirm(Currency from, Currency to, DateTime date) =>
        Providers.Count > 0 && Providers.All(p => p.NeverPublishesOn(date) || !p.BlocksMissConfirmation(from, to));

    private static string ComputeFingerprint(IEnumerable<ICurrencyExchangeRateProvider> providers)
    {
        var settings = new StringBuilder();
        foreach (var provider in providers)
        {
            var value = provider.MissCacheSettings ?? string.Empty;
            settings.Append(provider.GetType().FullName).Append(':').Append(value.Length).Append(':').Append(value);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.ToString())).AsSpan(0, 16));
    }
}