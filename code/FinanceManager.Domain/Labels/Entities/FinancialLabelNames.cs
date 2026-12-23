namespace FinanceManager.Domain.Labels.Entities;

/// <summary>The one rule for when two label names are the same: letter case and surrounding spaces are ignored.</summary>
public static class FinancialLabelNames
{
    public static IEqualityComparer<string> Comparer { get; } = new NameComparer();

    /// <summary>Labels by name. Older databases can hold duplicates; the label with the lowest id is used for them.</summary>
    public static Dictionary<string, FinancialLabel> ByName(IEnumerable<FinancialLabel> labels) =>
        labels.OrderBy(label => label.Id)
            .DistinctBy(label => label.Name, Comparer)
            .ToDictionary(label => label.Name, Comparer);

    private sealed class NameComparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => string.Equals(x?.Trim(), y?.Trim(), StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(string name) => StringComparer.OrdinalIgnoreCase.GetHashCode(name.Trim());
    }
}