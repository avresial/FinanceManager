using FinanceManager.Domain.Dashboard.Dtos;
using System.Text.Json;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

/// <summary>What the Range change card renders: the lines for one filter selection, identified by <see cref="Scope"/>.</summary>
public sealed record RangeChangeModel(string Scope, IReadOnlyList<RangeChangeLine> Lines)
{
    /// <summary>
    /// The filter selection a model belongs to, so a snapshot saved for another selection is not painted. Derived from the
    /// same <see cref="TransactionLogQuery"/> the page sends to the feed, so new filters on the query automatically flow into
    /// the scope. The range is kept to whole days (its end is usually "now") and paging fields are cleared.
    /// </summary>
    public static string ScopeOf(TransactionLogQuery query) => JsonSerializer.Serialize(query with
    {
        Start = TransactionLogQuery.AsUtc(query.Start).Date,
        End = TransactionLogQuery.AsUtc(query.End).Date,
        PageSize = 0,
        Cursor = null,
        Kinds = query.Kinds is { Count: > 0 } kinds ? [.. kinds.Distinct().Order()] : null,
        Currencies = NormalizeUpper(query.Currencies),
        Search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim(),
        Labels = NormalizeUpper(query.Labels),
        IncludeRunningTotals = false,
    });

    private static string[]? NormalizeUpper(IReadOnlyList<string>? values)
    {
        if (values is not { Count: > 0 }) return null;
        string[] normalized = [.. values.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
        return normalized.Length > 0 ? normalized : null;
    }
}