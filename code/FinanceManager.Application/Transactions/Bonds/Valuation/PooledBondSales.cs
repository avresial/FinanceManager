using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Shared;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Transactions.Bonds.Valuation;

/// <summary>
/// What each sale or redemption of a pooled bond position paid out, so returns and cash flows report the same amount. Sold units
/// are paid at their accrued value that day, priced from the position held when the day opened, so a full redemption pays what
/// the position was valued at. Units bought that same day have not accrued and pay their unit value.
/// </summary>
internal static class PooledBondSales
{
    /// <summary>
    /// The payout of every sale in the range, in the bond's currency, keyed by entry id. Null when it cannot be determined: more
    /// units are sold than were available at that moment, or the held position cannot be priced.
    /// The range must start at the beginning of a UTC day.
    /// </summary>
    public static Dictionary<long, decimal?> GetPayouts(
        OwnerLedgerRange range,
        IReadOnlyDictionary<int, BondDetails> bondDetails,
        PooledBondValuation valuation)
    {
        var walk = new OwnerLedgerWalk(range);
        Dictionary<long, decimal?> payouts = [];

        foreach (var day in range.Points.GroupBy(point => (point.PartitionId, Date: point.PostingDate.Date)))
        {
            if (day.All(point => point.ValueChange >= 0m)) continue;

            bondDetails.TryGetValue(day.Key.PartitionId, out var details);
            var held = walk.PositionAt(day.Key.PartitionId, day.Key.Date.AddTicks(-1));
            var heldUnits = held?.Value ?? 0m;
            var heldValue = 0m;
            var isHeldValueKnown = details is not null && held is not null && heldUnits > 0m
                && valuation.TryValueOn(held, DateOnly.FromDateTime(day.Key.Date), out heldValue) && heldValue > 0m;

            var availableUnits = heldUnits;
            var unsoldHeldUnits = Math.Max(heldUnits, 0m);
            foreach (var point in day.OrderBy(point => point.PostingDate).ThenBy(point => point.EntryId))
            {
                if (point.ValueChange >= 0m)
                {
                    availableUnits += point.ValueChange;
                    continue;
                }

                var units = -point.ValueChange;
                var isCovered = units <= availableUnits;
                availableUnits -= units;
                var fromHeld = Math.Min(units, unsoldHeldUnits);
                unsoldHeldUnits -= fromHeld;

                payouts[point.EntryId] = !isCovered || details is null || (fromHeld > 0m && !isHeldValueKnown)
                    ? null
                    : (units - fromHeld) * details.UnitValue + (fromHeld == 0m ? 0m : heldValue * fromHeld / heldUnits);
            }
        }

        return payouts;
    }
}