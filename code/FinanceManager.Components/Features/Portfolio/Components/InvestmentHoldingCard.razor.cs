using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Contracts.Portfolio;
using Microsoft.AspNetCore.Components;
using System.Globalization;
using System.Text;

namespace FinanceManager.Components.Features.Portfolio.Components;

public partial class InvestmentHoldingCard
{
    [Parameter] public PortfolioPricesDto? Portfolio { get; set; }
    [Parameter] public string Height { get; set; } = "390px";
    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public bool HasError { get; set; }
    [Parameter] public EventCallback OnRetry { get; set; }

    private string? _selected;
    private string? Headline
    {
        get
        {
            if (Portfolio is not { Holdings.Count: > 0 } portfolio) return null;
            var comparable = portfolio.Holdings.Count(h => Change(h) is not null);
            return comparable == 0 ? "No prices to compare" : $"{portfolio.Holdings.Count(h => Change(h) > 0)} of {comparable} above cost";
        }
    }

    private string Worth(HoldingPricesDto row) => row.Value is decimal value ? MoneyFormatter.Format(value, Portfolio?.Currency) : "Value unavailable";

    private static decimal? Change(HoldingPricesDto row) => row.Exclusion is null && row.Cost > 0
        ? (row.Value - row.Cost) / row.Cost * 100 : null;

    private static string Percent(decimal? change) => change switch
    {
        null => "—",
        > 0 and < 0.01m => "+<0.01%",
        < 0 and > -0.01m => "−<0.01%",
        _ => change.Value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "%"
    };

    private static (string Path, string? Baseline, string Split) Chart(HoldingPricesDto row)
    {
        decimal? basis = row.Units > 0 ? row.Cost / row.Units : null;
        var points = row.Prices.Append(basis).OfType<decimal>().ToArray();
        if (points.Length == 0) return ("", null, "");
        var low = points.Min();
        var high = points.Max();
        decimal Y(decimal price) => high == low ? 20 : 37 - (price - low) / (high - low) * 34;
        var path = new StringBuilder();
        var move = true;
        for (var i = 0; i < row.Prices.Length; i++)
        {
            if (row.Prices[i] is not decimal price)
            {
                move = true;
                continue;
            }
            path.Append(CultureInfo.InvariantCulture, $"{(move ? 'M' : 'L')}{i * 4} {Y(price):0.###}");
            // A round cap makes a single observed week visible without joining across a gap.
            if (move) path.Append("h0");
            move = false;
        }
        if (basis is not decimal paid) return (path.ToString(), null, "");
        var y = Y(paid);
        // Half a stroke below the line, so a price equal to the cost is not drawn half red.
        return (path.ToString(), y.ToString("0.###", CultureInfo.InvariantCulture), (y + 1).ToString("0.###", CultureInfo.InvariantCulture));
    }
}