using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;

namespace FinanceManager.Domain.Transactions.Bonds.Valuation;

/// <summary>
/// Which rate of a bond applies on a day: the one with the earliest last day that has not passed, whatever the stored order.
/// Of two rates with the same last day, which only older data can have, the one stored first applies.
/// </summary>
public sealed class BondRateSchedule
{
    private readonly List<(DateOnly LastDay, BondCalculationMethod Rate)> _rates = [];
    private readonly bool _hasUnreadableDate;

    public BondRateSchedule(BondDetails bond)
    {
        foreach (var rate in bond.CalculationMethods.Where(rate => rate.DateOperator == DateOperator.UntilDate).OrderBy(rate => rate.Id))
        {
            if (rate.GetLastDay() is DateOnly lastDay) _rates.Add((lastDay, rate));
            else _hasUnreadableDate = true;
        }

        _rates = [.. _rates.OrderBy(rate => rate.LastDay)];
    }

    public bool HasReadableRates => _rates.Count > 0;

    /// <summary>Beyond the last readable date a malformed rate may apply. A normal maturity remains readable.</summary>
    public bool CanPriceThrough(DateOnly day) => HasReadableRates && (!_hasUnreadableDate || day <= _rates[^1].LastDay);

    /// <summary>False when no rate can ever apply, because there is none or each has an unsupported date operator.</summary>
    public bool HasRates => _rates.Count > 0 || _hasUnreadableDate;

    /// <summary>The rate on <paramref name="day"/>, or null after the last one.</summary>
    /// <exception cref="FormatException">No readable rate applies, but one with an unreadable date might.</exception>
    public BondCalculationMethod? GetRate(DateOnly day) => GetRate(day, out _);

    internal BondCalculationMethod? GetRate(DateOnly day, out DateOnly lastApplicableDay)
    {
        foreach (var (lastDay, rate) in _rates)
        {
            if (day > lastDay) continue;
            lastApplicableDay = lastDay;
            return rate;
        }

        lastApplicableDay = default;

        return _hasUnreadableDate ? throw new FormatException("A calculation method of the bond has a date that cannot be read.") : null;
    }
}