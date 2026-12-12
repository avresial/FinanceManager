using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Shared;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Transactions.Bonds.Valuation;

/// <summary>
/// Values owner-pooled bond positions for one operation. A position's units are the pooled balance of a bond definition and
/// interest accrues from the latest pooled purchase's posting date (<see cref="AnchorDate"/>), so a later purchase restarts accrual
/// for every unit while a sale or redemption only lowers the unit count: the units kept keep their accrued value.
/// Daily prices of one (bond, anchor, units) combination come from a single history computed through the operation's last day,
/// which keeps a long-held bond from being re-accrued from its anchor on every day of a range. The histories belong to this
/// instance only; prices are also memoized in the request-scoped <see cref="BondDashboardContext"/> shared by the dashboard's services.
/// </summary>
internal sealed class PooledBondValuation(BondDashboardContext context, DateOnly throughDate)
{
    private readonly Dictionary<(int BondDetailsId, DateOnly AnchorDate, decimal Units), (Dictionary<DateOnly, decimal> Prices, DateOnly Through)> _histories = [];

    /// <summary>
    /// The day the position's units accrue from: the latest purchase. A position no purchase built (only sales, so oversold)
    /// falls back to its latest entry.
    /// </summary>
    public static DateOnly AnchorDate(OwnerLedgerPosition position) =>
        DateOnly.FromDateTime(position.LastIncreaseDate ?? position.LastPostingDate);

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
            value = Price(position, date, keepHistory);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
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

    private decimal Price(OwnerLedgerPosition position, DateOnly date, bool keepHistory)
    {
        if (position.Value == 0m) return 0m;

        var anchorDate = AnchorDate(position);
        return context.GetOrComputePrice(position.PartitionId, anchorDate, position.Value, date, () =>
        {
            if (date < anchorDate) return 0m;

            var details = context.GetDetails(position.PartitionId);
            var key = (position.PartitionId, anchorDate, position.Value);
            var hasHistory = _histories.TryGetValue(key, out var history) && date <= history.Through;
            if (!hasHistory && !keepHistory)
                return BondEntry.GetPrice(anchorDate, position.Value, date, details).GetValueOrDefault(date);

            // A date beyond the history's last day extends it once; later calls up to that day reuse it.
            if (!hasHistory)
            {
                var through = date > throughDate ? date : throughDate;
                history = (BondEntry.GetPrice(anchorDate, position.Value, through, details), through);
                _histories[key] = history;
            }

            return history.Prices.GetValueOrDefault(date);
        });
    }
}