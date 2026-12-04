using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared.Charting;

namespace FinanceManager.Components.Features.Dashboard.Models;

public static class DistributionSlices
{
    public const int MaxNamedSlices = 5;
    public const string OtherName = "Other";

    /// <summary>
    /// Sorts items by value and keeps the largest <see cref="MaxNamedSlices"/> as named slices. The rest are
    /// combined into one "Other" slice, unless only a single item would be left over: an "Other" that hides
    /// one name carries no benefit, so that item keeps its own slice. <paramref name="groupOther"/> is off when the items are in different
    /// currencies, because an "Other" total would add unlike units.
    /// </summary>
    public static List<DistributionSlice> Build(IEnumerable<NameValueResult> items, bool groupOther = true)
    {
        var sorted = items.Where(x => x.Value > 0).OrderByDescending(x => x.Value).ToList();
        var total = sorted.Sum(x => x.Value);
        if (total <= 0) return [];

        groupOther &= sorted.Count > MaxNamedSlices + 1;
        var named = groupOther ? sorted.Take(MaxNamedSlices).ToList() : sorted;
        var colors = ColorsProvider.GetDistributionColors();

        List<DistributionSlice> slices =
        [
            .. named.Select((item, index) => new DistributionSlice(
                DisplayName(item), item.Value, Percent(item.Value, total), colors[index % colors.Count], [],
                item.CurrencyCode, item.Kind, item.Name))
        ];

        if (groupOther)
        {
            var rest = sorted.Skip(MaxNamedSlices).ToList();
            var otherValue = rest.Sum(x => x.Value);
            // Without a conversion the grouped items keep their own currency, so "Other" is in it too when they all share one.
            var otherCurrency = rest.Select(x => x.CurrencyCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is [string shared] ? shared : null;
            slices.Add(new DistributionSlice(OtherName, otherValue, Percent(otherValue, total), ColorsProvider.OtherColor, rest, otherCurrency));
        }

        return slices;
    }

    /// <summary>The row label: a holding of a known class reads "Stock · CSPX", "Cash · PLN" or "Bond · EDO1235" so tickers, currencies and series are told apart.</summary>
    public static string DisplayName(NameValueResult item) =>
        string.IsNullOrWhiteSpace(item.Kind) ? item.Name
            : $"{item.Kind} \u00B7 {item.Name}{(item.IsPriced ? string.Empty : " · Not priced")}";

    private static decimal Percent(decimal value, decimal total) => Math.Round(value / total * 100m, 1);
}