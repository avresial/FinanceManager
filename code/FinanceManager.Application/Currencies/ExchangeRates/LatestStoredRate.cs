using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>Finds the newest rate in the database however old it is, for when a whole range has none.</summary>
internal static class LatestStoredRate
{
    public static async Task<decimal?> FindAsync(IExchangeRateRepository repository, Currency from, Currency to, CancellationToken ct)
    {
        if (await FindDirectAsync(repository, from.ShortName, to.ShortName, ct) is decimal direct) return direct;

        var usd = DefaultCurrency.USD.ShortName;
        if (IsUsd(from) || IsUsd(to)) return null;

        return await FindDirectAsync(repository, from.ShortName, usd, ct) is decimal fromUsd
            && await FindDirectAsync(repository, usd, to.ShortName, ct) is decimal usdTo
            ? fromUsd * usdTo
            : null;

        bool IsUsd(Currency currency) => string.Equals(currency.ShortName.Trim(), usd, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<decimal?> FindDirectAsync(IExchangeRateRepository repository, string from, string to, CancellationToken ct)
    {
        var direct = await repository.GetLatestDate(from, to, ct);
        var inverse = await repository.GetLatestDate(to, from, ct);
        if (direct is DateTime directDate && (inverse is null || directDate >= inverse))
            return await repository.Get(from, to, directDate, ct);

        return inverse is DateTime inverseDate && await repository.Get(to, from, inverseDate, ct) is decimal rate && rate != 0
            ? 1m / rate
            : null;
    }
}