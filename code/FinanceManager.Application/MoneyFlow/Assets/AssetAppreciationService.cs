using FinanceManager.Application.Dashboard;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Services;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.MoneyFlow.Assets;

/// <summary>Values each pooled position in its denomination before aggregating by currency.</summary>
internal sealed class AssetAppreciationService(
    IBondTransactionReader bonds,
    BondDashboardContext bondContext,
    IBondUnrealizedGainLossCalculator bondCalculator,
    IInvestmentTransactionRepository trades,
    IAssetListingRepository listings,
    AssetsServiceInvestment investments) : IAssetAppreciationService
{
    public Task<IReadOnlyList<AssetAppreciationGroup>> GetByCurrencyAsync(
        int userId, TransactionKind kind, DateTime asOf, IReadOnlySet<string> currencies, CancellationToken ct = default)
    {
        asOf = DashboardReadCutoff.Clamp(TransactionLogQuery.AsUtc(asOf), DateTime.UtcNow);
        return kind switch
        {
            TransactionKind.Bond => GetBondsAsync(userId, asOf, currencies, ct),
            TransactionKind.Investment => GetInvestmentsAsync(userId, asOf, currencies, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private async Task<IReadOnlyList<AssetAppreciationGroup>> GetBondsAsync(
        int userId, DateTime asOf, IReadOnlySet<string> currencies, CancellationToken ct)
    {
        var held = (await bonds.GetPositions(userId, asOf, ct)).Where(p => p.Value > 0m).ToList();
        if (held.Count == 0) return [];

        var details = await bondContext.LoadReferencedDetailsAsync(held.Select(p => p.PartitionId), ct);
        List<AssetAppreciationGroup> results = [];
        foreach (var group in held.GroupBy(p => CurrencyCode(details.GetValueOrDefault(p.PartitionId)?.Currency.ShortName))
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            if (group.Key is not string code)
            {
                results.Add(Unavailable(group.Count()));
                continue;
            }
            if (currencies.Count > 0 && !currencies.Contains(code)) continue;

            List<UnrealizedGainLossInstrumentResult> rows = [];
            foreach (var position in group)
            {
                ct.ThrowIfCancellationRequested();
                BondDetails definition = details[position.PartitionId];
                if (await bondCalculator.CalculateAsync(position, definition, definition.Currency, asOf) is { } result)
                    rows.Add(result);
            }
            var missingBonds = rows.Where(row => row.IsExcludedFromTotals && !row.IsPriced).Select(row => row.InstrumentName).Distinct().Order(StringComparer.Ordinal).ToList();
            results.Add(Summarize(code, rows) with { MissingBondNames = missingBonds.Count == 0 ? null : string.Join(", ", missingBonds) });
        }
        return results;
    }

    private async Task<IReadOnlyList<AssetAppreciationGroup>> GetInvestmentsAsync(
        int userId, DateTime asOf, IReadOnlySet<string> currencies, CancellationToken ct)
    {
        var held = (await trades.GetHoldingsByUserAsOf(userId, DateOnly.FromDateTime(asOf), ct)).Where(h => h.Units > 0m).ToList();
        if (held.Count == 0) return [];

        var currenciesByListing = (await listings.GetByIds(held.Select(h => h.AssetListingId).ToArray(), ct))
            .ToDictionary(l => l.Id, l => ListingCurrencyCode(l.TradingCurrency));
        var selected = currencies.Select(ListingCurrencyCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = held.GroupBy(h => currenciesByListing.GetValueOrDefault(h.AssetListingId))
            .Where(g => g.Key is null || selected.Count == 0 || selected.Contains(g.Key))
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        // Every currency group values against the same capital history, so it is read once here rather than once per group.
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs = groups.Any(g => g.Key is not null)
            ? await trades.GetCapitalFlowInputsByUser(userId, DateOnly.FromDateTime(asOf), ct)
            : [];
        List<AssetAppreciationGroup> results = [];
        foreach (var group in groups)
        {
            if (group.Key is not string code)
            {
                results.Add(Unavailable(group.Count()));
                continue;
            }

            var rows = await investments.GetInstrumentsInCurrencyAsync(userId, group.ToList(), new Currency(0, code, code),
                asOf, capitalInputs, ct);
            results.Add(Summarize(code, rows));
        }
        return results;
    }

    private static string? CurrencyCode(string? code)
    {
        var trimmed = code?.Trim().ToUpperInvariant();
        return trimmed is { Length: 3 } && trimmed.All(char.IsAsciiLetter) ? trimmed : null;
    }

    private static string? ListingCurrencyCode(string? code) =>
        // Quote units such as GBX are valued in their major currency, like the stored market quotes and purchase costs.
        code?.Trim() is string trimmed && DefaultCurrency.MinorQuoteUnits.TryGetValue(trimmed, out var major) ? major : CurrencyCode(code);

    private static AssetAppreciationGroup Unavailable(int count) => new(null, 0m, 0m, 0, count, 0);

    private static AssetAppreciationGroup Summarize(string code, List<UnrealizedGainLossInstrumentResult> rows)
    {
        var included = rows.Where(row => !row.IsExcludedFromTotals).ToList();
        return new(code, included.Sum(row => row.CostBasis), included.Sum(row => row.CurrentValue ?? 0m),
            included.Count, rows.Count - included.Count, included.Count(row => !row.IsPriced));
    }
}