namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>
/// One read of an owner's history. <paramref name="Direction"/> narrows to inflows or outflows;
/// <paramref name="Labels"/> keeps the entries carrying any of the named labels;
/// <paramref name="Search"/> also matches label names.
/// </summary>
public record OwnerHistoryQuery(DateTime? Start, DateTime? End, int Take, OwnerHistoryBoundary? Boundary = null,
    IReadOnlyList<string>? Currencies = null, string? Search = null, bool IncludeDetails = true,
    TransactionFlow? Direction = null, IReadOnlyList<string>? Labels = null)
{
    /// <summary>The requested currencies trimmed, upper-cased and de-duplicated, so readers match them against upper-cased codes.</summary>
    public IReadOnlyList<string> NormalizedCurrencies() =>
        Currencies is null ? [] : [.. Currencies.Select(code => code.Trim().ToUpperInvariant()).Where(code => code.Length > 0).Distinct()];

    /// <summary>The requested label names trimmed, upper-cased and de-duplicated, so readers match them case-insensitively against upper-cased names.</summary>
    public IReadOnlyList<string> NormalizedLabels() =>
        Labels is null ? [] : [.. Labels.Select(name => name.Trim().ToUpperInvariant()).Where(name => name.Length > 0).Distinct()];
}