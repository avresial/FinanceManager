using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;

namespace FinanceManager.Domain.Transactions.Bonds.Valuation;

/// <summary>
/// What the units a single bond entry bought were worth on its posting date and are worth today, in the bond's currency.
/// The units accrue from that entry's own posting date, so this is not the owner's pooled bond value.
/// </summary>
public record BondEntryValuation(
    decimal UnitPriceAtPosting,
    decimal UnitPriceNow,
    decimal ValueAtPosting,
    decimal ValueNow,
    GainLoss GainLoss,
    string Currency)
{
    /// <summary>
    /// Values a purchase with the bond accrual model (<see cref="BondEntry.GetPrice"/>).
    /// Returns null when there is nothing meaningful to show: a sale, missing bond details or calculation methods,
    /// a posting date after <paramref name="today"/>, or a non-positive value, so a caller never shows a misleading
    /// zero valuation or a -100% loss.
    /// </summary>
    public static BondEntryValuation? TryCompute(BondEntry entry, BondDetails? details, DateOnly today)
    {
        var units = entry.ValueChange;
        if (units <= 0m || details is null || details.CalculationMethods.Count == 0) return null;

        var postingDay = DateOnly.FromDateTime(entry.PostingDate);
        if (today < postingDay) return null;

        var prices = BondEntry.GetPrice(postingDay, units, today, details);
        var valueAtPosting = prices.GetValueOrDefault(postingDay);
        var valueNow = prices.GetValueOrDefault(today);
        if (valueAtPosting <= 0m || valueNow <= 0m) return null;

        return new BondEntryValuation(
            valueAtPosting / units,
            valueNow / units,
            valueAtPosting,
            valueNow,
            new GainLoss(valueAtPosting, valueNow),
            details.Currency.ShortName);
    }
}