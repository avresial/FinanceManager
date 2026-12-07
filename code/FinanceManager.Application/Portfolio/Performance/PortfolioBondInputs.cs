using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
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
    DateTime EndInstant)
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
        var walk = new OwnerLedgerWalk(range);
        var details = await bondDashboardContext.LoadReferencedDetailsAsync(walk.PartitionIds, cancellationToken);
        return new(range, walk, details, new PooledBondValuation(bondDashboardContext, DateOnly.FromDateTime(endDate)), endInstant);
    }

    /// <summary>
    /// What each sale or redemption in the period paid out, in the bond's currency, keyed by entry id: the sold units' accrued value
    /// that day, priced from the position held when the day opened, so a full redemption pays what the position was valued at.
    /// Units bought that same day have not accrued and pay their unit value. False when the held position cannot be priced or more
    /// units are sold than were available.
    /// </summary>
    public bool TryGetWithdrawalProceeds(out IReadOnlyDictionary<long, decimal> proceedsByEntryId)
    {
        Dictionary<long, decimal> result = [];
        proceedsByEntryId = result;

        foreach (var day in Range.Points.GroupBy(point => (point.PartitionId, Date: point.PostingDate.Date)))
        {
            var sales = day.Where(point => point.ValueChange < 0m).OrderBy(point => point.PostingDate).ThenBy(point => point.EntryId).ToList();
            if (sales.Count == 0) continue;
            if (!Details.TryGetValue(day.Key.PartitionId, out var details)) return false;

            var held = Walk.PositionAt(day.Key.PartitionId, day.Key.Date.AddTicks(-1));
            var heldUnits = held?.Value ?? 0m;
            if (-sales.Sum(sale => sale.ValueChange) > heldUnits + day.Where(point => point.ValueChange > 0m).Sum(point => point.ValueChange))
                return false;

            var heldValue = 0m;
            if (held is not null && heldUnits > 0m
                && (!Valuation.TryValueOn(held, DateOnly.FromDateTime(day.Key.Date), out heldValue) || heldValue <= 0m))
                return false;

            var remainingHeldUnits = Math.Max(heldUnits, 0m);
            foreach (var sale in sales)
            {
                var units = -sale.ValueChange;
                var fromHeld = Math.Min(units, remainingHeldUnits);
                remainingHeldUnits -= fromHeld;
                result[sale.EntryId] = (units - fromHeld) * details.UnitValue
                    + (fromHeld == 0m ? 0m : heldValue * fromHeld / heldUnits);
            }
        }

        return true;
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
        total = 0m;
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
                total = 0m;
                return false;
            }

            total += converted;
        }

        return true;
    }
}