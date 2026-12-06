using FinanceManager.Components.Features.Dashboard.Models;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

/// <summary>What the Range change card renders: the lines for one filter selection, identified by <see cref="Scope"/>.</summary>
public sealed record RangeChangeModel(string Scope, IReadOnlyList<RangeChangeLine> Lines)
{
    /// <summary>
    /// The filter selection a model belongs to, so a snapshot saved for another selection is not painted. The range is kept to whole days:
    /// its end is usually "now", which would otherwise make every visit a different selection.
    /// </summary>
    public static string ScopeOf(DateTime start, DateTime end, TransactionLogFilter filter, string? search) => string.Join('|',
        start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        string.Join(',', filter.Kinds.Distinct().Order()),
        string.Join(',', filter.Currencies.Select(code => code.Trim().ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal)),
        search?.Trim() ?? string.Empty);
}