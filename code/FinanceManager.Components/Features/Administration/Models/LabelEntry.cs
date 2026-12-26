using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>One label of the admin list, with what the user is changing on it. It outlives its row, which search and paging take away.</summary>
public sealed class LabelEntry(FinancialLabel label)
{
    public int Id { get; } = label.Id;
    public string Name { get; set; } = label.Name;

    /// <summary>The name the list is sorted by. A renamed label keeps its place until the page is opened again.</summary>
    public string SortName { get; } = label.Name;

    /// <summary>What the row shows; null when nothing is set. It is ahead of <see cref="SavedSpending"/> while it is being saved.</summary>
    public string? Spending { get; set; } = SpendingOf(label);
    public string? SavedSpending { get; set; } = SpendingOf(label);

    /// <summary>The typed name while it is being edited, else null.</summary>
    public string? Draft { get; set; }
    public string? DraftProblem { get; set; }

    public bool IsSavingName { get; set; }
    public bool IsSavingSpending { get; set; }
    public bool IsRemoving { get; set; }

    private static string? SpendingOf(FinancialLabel label) =>
        label.Classifications.FirstOrDefault(item => item.Kind == FinancialLabelClassificationCatalog.SpendingNecessityKind)?.Value;
}