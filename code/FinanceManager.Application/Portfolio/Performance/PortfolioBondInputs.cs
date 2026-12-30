using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Transactions.Shared;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Portfolio.Performance;

/// <summary>
/// The owner's pooled bond ledger for one performance calculation: opening balances plus every entry in the period, the shared
/// running-balance walk over them, and the single pooled valuation that prices its positions. MWR, TWR, attribution and the FX
/// effect only convert what this prices, so bond arithmetic lives in one place.
/// </summary>
internal sealed record PortfolioBondInputs(
    OwnerLedgerRange Range,
    OwnerLedgerWalk Walk,
    IReadOnlyDictionary<int, BondDetails> Details,
    PooledBondValuation Valuation,
    DateTime EndInstant,
    IReadOnlyList<string> MissingBonds)
{
    public bool IsEmpty => Range.IsEmpty;

    /// <summary>False when a bond with an opening balance or an entry in the period has no stored definition.</summary>
    public bool HasAllDetails => Walk.PartitionIds.All(Details.ContainsKey);

    /// <summary>The pooled positions at the end of the period's last day.</summary>
    public IReadOnlyList<OwnerLedgerPosition> EndingPositions => Walk.At(EndInstant);

    /// <summary>
    /// Loads the bond ledger for [<paramref name="startDate"/>, <paramref name="endDate"/>]. Entries posted at any time on
    /// <paramref name="endDate"/> belong to the period, so the range ends with that UTC day.
    /// </summary>
    public static async Task<PortfolioBondInputs> LoadAsync(
        IBondTransactionReader bondTransactionReader,
        BondDashboardContext bondDashboardContext,
        int userId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken)
    {
        var endInstant = DateTime.SpecifyKind(endDate.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);
        var range = await bondTransactionReader.GetValueRange(
            userId, DateTime.SpecifyKind(startDate.Date, DateTimeKind.Utc), endInstant, cancellationToken);
        var walk = OwnerLedgerWalk.ForBonds(range);
        var loaded = await bondDashboardContext.LoadReferencedDetailsAsync(walk.PartitionIds, cancellationToken);
        var details = new Dictionary<int, BondDetails>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        HashSet<int> omitted = [];
        var endDay = DateOnly.FromDateTime(endDate);

        // A sale needs the accrued price on its posting day, even for a bond fully sold before the end.
        var lastSales = range.Points.Where(point => point.ValueChange < 0m)
            .GroupBy(point => point.PartitionId)
            .ToDictionary(group => group.Key, group => group.Max(point => point.PostingDate));
        foreach (var id in walk.PartitionIds)
        {
            if (!loaded.TryGetValue(id, out var bond)) continue; // HasAllDetails must still fail.
            var ending = walk.PositionAt(id, endInstant);
            var heldAtEnd = ending is { Value: > 0m };
            var sold = lastSales.TryGetValue(id, out var sale);
            if ((heldAtEnd || sold) && !new BondRateSchedule(bond).CanPriceThrough(heldAtEnd ? endDay : DateOnly.FromDateTime(sale)))
            {
                omitted.Add(id);
                missing.Add(bond.Name);
            }
            else
                details.Add(id, bond);
        }

        // Remove whole partitions before any consumer builds cash flows, daily values or FX intervals.
        if (omitted.Count > 0)
        {
            // Leave an oversold ledger invalid even when the same bond also lacks a rate.
            var balances = range.Opening.Where(p => omitted.Contains(p.PartitionId)).ToDictionary(p => p.PartitionId, p => p.Value);
            foreach (var point in range.Points.Where(p => omitted.Contains(p.PartitionId)))
            {
                var units = balances.GetValueOrDefault(point.PartitionId) + point.ValueChange;
                if (units < 0m)
                {
                    omitted.Remove(point.PartitionId);
                    details.Add(point.PartitionId, loaded[point.PartitionId]);
                }
                balances[point.PartitionId] = units;
            }
            range = range.For(walk.PartitionIds.Except(omitted).ToHashSet());
            walk = OwnerLedgerWalk.ForBonds(range);
        }
        return new(range, walk, details, new PooledBondValuation(bondDashboardContext, endDay), endInstant, missing.ToArray());
    }

    /// <summary>
    /// The <see cref="PooledBondSales"/> payout of each sale or redemption in the period. False when any of them cannot be determined.
    /// </summary>
    public bool TryGetWithdrawalProceeds(out IReadOnlyDictionary<long, decimal> proceedsByEntryId)
    {
        var payouts = PooledBondSales.GetPayouts(Range, Details, Valuation);
        proceedsByEntryId = payouts.Where(x => x.Value is not null).ToDictionary(x => x.Key, x => x.Value.GetValueOrDefault());
        return proceedsByEntryId.Count == payouts.Count;
    }

    /// <summary>
    /// Total value of the positions on <paramref name="valuationDate"/> in the target currency. False when a held bond has no
    /// definition, cannot be priced or priced to zero, or its currency has no rate on that date.
    /// </summary>
    public bool TryValue(
        IEnumerable<OwnerLedgerPosition> positions,
        IReadOnlyDictionary<string, IReadOnlyDictionary<DateTime, decimal>> ratesByCurrency,
        Currency targetCurrency,
        DateOnly valuationDate,
        out decimal total)
    {
        var complete = TryGetValues(positions, ratesByCurrency, targetCurrency, valuationDate, out var values);
        total = values.Values.Sum();
        return complete;
    }

    /// <summary>The value of each position by bond id, under the rules of <see cref="TryValue"/>. Empty when it returns false.</summary>
    public bool TryGetValues(
        IEnumerable<OwnerLedgerPosition> positions,
        IReadOnlyDictionary<string, IReadOnlyDictionary<DateTime, decimal>> ratesByCurrency,
        Currency targetCurrency,
        DateOnly valuationDate,
        out Dictionary<long, decimal> values)
    {
        values = [];
        foreach (var position in positions)
        {
            if (position.Value == 0m) continue;

            if (!Details.TryGetValue(position.PartitionId, out var details)
                || !Valuation.TryValueOn(position, valuationDate, out var value)
                || value == 0m
                || !PortfolioDailyValuation.TryConvert(
                    value,
                    PortfolioRates.NormalizeCurrency(details.Currency.ShortName),
                    valuationDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    targetCurrency,
                    ratesByCurrency,
                    out var converted))
            {
                values = [];
                return false;
            }

            values[position.PartitionId] = converted;
        }

        return true;
    }
}