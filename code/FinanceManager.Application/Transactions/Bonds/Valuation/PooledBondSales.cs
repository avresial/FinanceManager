using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Shared;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Transactions.Bonds.Valuation;

/// <summary>
/// What each sale or redemption of a pooled bond position paid out, so returns and cash flows report the same amount. Units held
/// when the day opened are paid the value the position loses that day: its value before the sale minus the value of the units it
/// keeps, which accrue from the same purchase (see <see cref="PooledBondValuation"/>). So the kept value plus the payout equals the
/// value before, and a full redemption pays what the position was valued at. Units bought that same day have not accrued and pay
/// their unit value.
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
            var date = DateOnly.FromDateTime(day.Key.Date);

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
                var heldPayout = 0m;
                var isHeldPayoutKnown = fromHeld == 0m
                    || TryGetValueLost(held!, unsoldHeldUnits, unsoldHeldUnits - fromHeld, date, valuation, out heldPayout);
                unsoldHeldUnits -= fromHeld;

                payouts[point.EntryId] = !isCovered || details is null || !isHeldPayoutKnown
                    ? null
                    : (units - fromHeld) * details.UnitValue + heldPayout;
            }
        }

        return payouts;
    }

    // The value of the held units before the sale minus that of the units kept, both accruing from the held position's purchase.
    // Unknown when the units before the sale cannot be priced or price to zero.
    private static bool TryGetValueLost(
        OwnerLedgerPosition held, decimal unitsBefore, decimal unitsAfter, DateOnly date, PooledBondValuation valuation, out decimal valueLost)
    {
        valueLost = 0m;
        if (!valuation.TryValueOnDay(held with { Value = unitsBefore }, date, out var before) || before <= 0m
            || !valuation.TryValueOnDay(held with { Value = unitsAfter }, date, out var after))
            return false;

        valueLost = before - after;
        return true;
    }
}