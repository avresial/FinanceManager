using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Transactions.Shared;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Transactions.Bonds.Valuation;

/// <summary>
/// Values owner-pooled bonds one remaining purchase lot at a time. Each lot keeps its own accrual date.
/// Sales consume the oldest units first. Pricing the kept units with their original anchors preserves their interest.
/// Daily prices of one (bond, anchor, units) combination come from a single history computed through the operation's last day,
/// which keeps a long-held bond from being re-accrued from its anchor on every day of a range. The histories belong to this
/// instance only; prices are also memoized in the request-scoped <see cref="BondDashboardContext"/> shared by the dashboard's services.
/// </summary>
internal sealed class PooledBondValuation(BondDashboardContext context, DateOnly throughDate)
{
    private readonly Dictionary<(int BondDetailsId, DateOnly AnchorDate, decimal Units), (Dictionary<DateOnly, decimal> Prices, DateOnly Through)> _histories = [];

    private readonly Dictionary<int, bool> _hasReadableRates = [];
    private readonly HashSet<(int BondDetailsId, DateOnly AnchorDate, decimal Units)> _failedHistories = [];

    public static bool TryValueWithDetails(OwnerLedgerPosition position, DateOnly date, BondDetails details, out decimal value)
    {
        value = 0m;
        if (!new BondRateSchedule(details).HasReadableRates) return false;

        try
        {
            value = ValueWithDetails(position, date, details);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>Values an isolated position when the caller already has its definition.</summary>
    public static decimal ValueWithDetails(OwnerLedgerPosition position, DateOnly date, BondDetails details) =>
        position.RemainingLots().Sum(lot => LotValue(lot.Date, lot.Units, date, details));

    private static decimal LotValue(DateOnly anchor, decimal units, DateOnly date, BondDetails details) =>
        BondEntry.GetClosingPrice(anchor, units, date, details);

    /// <summary>Loads the definitions of every bond the given positions hold, so valuation can run synchronously.</summary>
    public static Task LoadDetailsAsync(BondDashboardContext context, IEnumerable<OwnerLedgerPosition> positions, CancellationToken ct = default) =>
        context.LoadReferencedDetailsAsync(positions.Where(p => p.Value != 0m).Select(p => p.PartitionId), ct);

    /// <summary>Loads the definitions of every bond that has an opening balance or an entry in the walked range.</summary>
    public static Task LoadDetailsAsync(BondDashboardContext context, OwnerLedgerWalk walk, CancellationToken ct = default) =>
        context.LoadReferencedDetailsAsync(walk.PartitionIds, ct);

    /// <summary>
    /// Non-throwing counterpart of <see cref="ValueOn"/> for performance calculations that report "unavailable" instead of failing:
    /// false when an active position has no definition or its calculation methods cannot price the date.
    /// </summary>
    public bool TryValueOn(OwnerLedgerPosition position, DateOnly date, out decimal value) =>
        TryPrice(position, date, keepHistory: true, out value);

    /// <summary>
    /// <see cref="TryValueOn"/> for one-off unit counts, such as the units before and after each sale: the day is priced without
    /// keeping a daily history for that unit count, so many sales of one position don't retain a history each.
    /// </summary>
    public bool TryValueOnDay(OwnerLedgerPosition position, DateOnly date, out decimal value) =>
        TryPrice(position, date, keepHistory: false, out value);

    private bool TryPrice(OwnerLedgerPosition position, DateOnly date, bool keepHistory, out decimal value)
    {
        try
        {
            if (position.Value != 0m)
            {
                if (!_hasReadableRates.TryGetValue(position.PartitionId, out var hasRates))
                    _hasReadableRates[position.PartitionId] = hasRates = new BondRateSchedule(context.GetDetails(position.PartitionId)).HasReadableRates;
                if (!hasRates)
                {
                    value = 0m;
                    return false;
                }
            }

            value = keepHistory
                ? position.RemainingLots().Sum(lot => PriceLot(position.PartitionId, lot.Date, lot.Units, date, keepHistory: true, tolerateLaterFailure: true))
                : Price(position, date, keepHistory: false);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException)
        {
            value = 0m;
            return false;
        }
    }

    /// <summary>
    /// The value of the position on <paramref name="date"/>. Throws the existing <see cref="InvalidOperationException"/> when an active
    /// (non-zero) position has no definition or no calculation methods.
    /// </summary>
    public decimal ValueOn(OwnerLedgerPosition position, DateOnly date) => Price(position, date, keepHistory: true);

    /// <summary>Values a position for one date without building a daily history. Pricing errors propagate as in <see cref="ValueOn"/>.</summary>
    public decimal ValueOnDay(OwnerLedgerPosition position, DateOnly date) => Price(position, date, keepHistory: false);

    private decimal Price(OwnerLedgerPosition position, DateOnly date, bool keepHistory) =>
        position.RemainingLots().Sum(lot => PriceLot(position.PartitionId, lot.Date, lot.Units, date, keepHistory));

    private decimal PriceLot(int id, DateOnly anchorDate, decimal units, DateOnly date, bool keepHistory, bool tolerateLaterFailure = false) =>
        context.GetOrComputePrice(id, anchorDate, units, date, (Valuation: this, KeepHistory: keepHistory, TolerateLaterFailure: tolerateLaterFailure),
            static (state, bondId, anchor, count, day) =>
                state.Valuation.ComputeLotPrice(bondId, anchor, count, day, state.KeepHistory, state.TolerateLaterFailure));

    private decimal ComputeLotPrice(int id, DateOnly anchorDate, decimal units, DateOnly date, bool keepHistory, bool tolerateLaterFailure)
    {
        if (date < anchorDate) return 0m;

        var details = context.GetDetails(id);
        var key = (id, anchorDate, units);
        var hasHistory = _histories.TryGetValue(key, out var history) && date <= history.Through;
        if (!hasHistory && (!keepHistory || (tolerateLaterFailure && _failedHistories.Contains(key))))
            return LotValue(anchorDate, units, date, details);

        // Extend the history once when the requested day is beyond its end.
        if (!hasHistory)
        {
            var through = date > throughDate ? date : throughDate;
            try
            {
                history = (BondEntry.GetPrice(anchorDate, units, through, details), through);
                _histories[key] = history;
            }
            catch (Exception ex) when (tolerateLaterFailure && ex is (FormatException or OverflowException))
            {
                // A rate used later in the range can fail without invalidating this day's value.
                _failedHistories.Add(key);
                return LotValue(anchorDate, units, date, details);
            }
        }

        return history.Prices.GetValueOrDefault(date);
    }
}