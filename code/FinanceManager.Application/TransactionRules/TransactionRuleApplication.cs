using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.TransactionRules;
using FinanceManager.Domain.TransactionRules.Models;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;

namespace FinanceManager.Application.TransactionRules;

/// <summary>
/// A loaded, reusable transaction-rule application for one import or batch operation.
/// </summary>
public sealed class TransactionRuleApplication(
    IReadOnlyCollection<TransactionRule> rules,
    IReadOnlyCollection<FinancialLabel> availableLabels)
{
    private readonly Lazy<Dictionary<string, FinancialLabel>> _availableByName =
        new(() => FinancialLabelNames.ByName(availableLabels));

    /// <summary>False when no entry can change, so there is no reason to read any.</summary>
    public bool HasEnabledRules => rules.Any(rule => rule.IsEnabled);

    public bool ApplyTo(CashEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var facts = ToFacts(entry);
        var result = TransactionRuleEngine.Run(rules, facts);
        if (!result.HasChanges) return false;

        var availableByName = _availableByName.Value;
        // Attached labels can have the same name (Food and FOOD), so each final name claims
        // an unused attached label, preferring an exact-case match, before falling back to
        // the user's available labels. This keeps both IDs when rules leave labels unchanged.
        var unclaimedAttached = entry.Labels.ToList();
        var resolvedLabels = result.FinalFacts.Labels
            .Select(name => ClaimAttached(unclaimedAttached, name) ?? availableByName.GetValueOrDefault(name))
            .OfType<FinancialLabel>()
            .DistinctBy(label => label.Id)
            .ToList();
        var finalContractor = string.IsNullOrWhiteSpace(result.FinalFacts.Contractor) ? null : result.FinalFacts.Contractor;
        var contractorChanged = !string.Equals(entry.ContractorDetails, finalContractor, StringComparison.Ordinal);
        var descriptionChanged = !string.Equals(entry.Description, result.FinalFacts.Description, StringComparison.Ordinal);
        var labelsChanged = !entry.Labels.Select(label => label.Id).SequenceEqual(resolvedLabels.Select(label => label.Id));
        if (!contractorChanged && !descriptionChanged && !labelsChanged)
            return false;

        entry.ContractorDetails = finalContractor;
        entry.Description = result.FinalFacts.Description;
        entry.Labels = resolvedLabels;
        return true;
    }

    private static FinancialLabel? ClaimAttached(List<FinancialLabel> unclaimed, string name)
    {
        var label = unclaimed.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal))
            ?? unclaimed.FirstOrDefault(candidate => FinancialLabelNames.Comparer.Equals(candidate.Name, name));
        if (label is not null)
            unclaimed.Remove(label);
        return label;
    }

    internal static TransactionFacts ToFacts(CashEntry entry) =>
        new(entry.ContractorDetails ?? string.Empty, entry.Description, Math.Abs(entry.ValueChange), DirectionOf(entry.ValueChange),
            entry.Labels.Select(label => label.Name).ToList());

    internal static TransactionFacts ToFacts(CashLogEntry entry) =>
        new(entry.ContractorDetails ?? string.Empty, entry.Description, Math.Abs(entry.ValueChange), DirectionOf(entry.ValueChange),
            entry.Labels.Select(label => label.Name).ToList());

    /// <summary>A detached copy of a history row the rules can be applied to, so previews resolve labels exactly like a real write without touching storage.</summary>
    internal static CashEntry ToSandboxEntry(CashLogEntry entry) =>
        new(entry.EntryId, entry.PostingDate, entry.ValueChange)
        {
            CurrencyId = entry.CurrencyId,
            Description = entry.Description,
            ContractorDetails = entry.ContractorDetails,
            Labels = [.. entry.Labels]
        };

    private static TransactionDirection DirectionOf(decimal valueChange) => valueChange switch
    {
        > 0 => TransactionDirection.Income,
        < 0 => TransactionDirection.Expense,
        _ => TransactionDirection.Transfer
    };
}