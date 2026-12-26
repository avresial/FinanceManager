using FinanceManager.Application.Shared.Persistence;
using FinanceManager.Application.TransactionRules;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.TransactionRules.Repositories;

namespace FinanceManager.Application.Labels.Changes;

public sealed class LabelChangeService(
    IFinancialLabelsRepository labelsRepository,
    ITransactionRuleRepository ruleRepository,
    IAtomicOperation atomicOperation) : ILabelChangeService
{
    // Repeatable read, so a rule edited meanwhile makes the rename fail rather than lose the edit.
    public Task<LabelChangeResult> Rename(int labelId, string newName, string? expectedName = null, CancellationToken cancellationToken = default) =>
        atomicOperation.ExecuteRepeatableReadAsync(Locked(async (labels, token) =>
        {
            var renamed = labels.SingleOrDefault(label => label.Id == labelId);
            if (expectedName is not null && renamed?.Name != expectedName)
                return new(LabelChangeOutcome.ChangedMeanwhile);
            if (!WellKnownFinancialLabels.IsSalary(newName) && IsOnlySalaryLabel(labels, labelId))
                return new(LabelChangeOutcome.LastSalaryLabel);
            if (labels.FirstOrDefault(label => label.Id != labelId && FinancialLabelNames.Comparer.Equals(label.Name, newName)) is FinancialLabel existing)
                return new(LabelChangeOutcome.NameTaken, existing.Name);
            if (renamed is null)
                return new(LabelChangeOutcome.NotSaved);

            // Older databases can hold duplicate names; rules mean the one with the lowest id.
            var oldName = renamed.Name;
            var usedByRules = FinancialLabelNames.ByName(labels)[oldName].Id == labelId;
            if (!await labelsRepository.UpdateName(labelId, newName.Trim(), token))
                return new(LabelChangeOutcome.NotSaved);

            if (usedByRules)
                await RenameInRules(oldName, newName.Trim(), token);

            return new(LabelChangeOutcome.Saved);
        }), cancellationToken);

    // Read committed, so a transaction that gets the label while this waits does not fail the removal.
    public Task<LabelChangeResult> Delete(int labelId, CancellationToken cancellationToken = default) =>
        atomicOperation.ExecuteAsync(Locked(async (labels, token) =>
        {
            if (IsOnlySalaryLabel(labels, labelId))
                return new(LabelChangeOutcome.LastSalaryLabel);

            return Stored(await labelsRepository.Delete(labelId, token));
        }), cancellationToken);

    public Task<LabelChangeResult> Classify(int labelId, string kind, string value, string? expectedValue = null, CancellationToken cancellationToken = default) =>
        atomicOperation.ExecuteAsync(Locked(async (labels, token) =>
        {
            if (expectedValue is not null)
            {
                var stored = labels.SingleOrDefault(label => label.Id == labelId)?.Classifications.SingleOrDefault(item => item.Kind == kind);
                if (!string.Equals(stored?.Value, expectedValue, StringComparison.OrdinalIgnoreCase))
                    return new(LabelChangeOutcome.ChangedMeanwhile);
            }

            return Stored(await labelsRepository.AddClassification(labelId, kind, value, token));
        }), cancellationToken);

    private Func<CancellationToken, Task<LabelChangeResult>> Locked(
        Func<List<FinancialLabel>, CancellationToken, Task<LabelChangeResult>> change) =>
        async token =>
        {
            // Before the first read, so the checks see what an overlapping change has stored.
            await labelsRepository.LockForChange(token);
            return await change(await labelsRepository.GetLabels(token).ToListAsync(token), token);
        };

    private static LabelChangeResult Stored(bool isStored) => new(isStored ? LabelChangeOutcome.Saved : LabelChangeOutcome.NotSaved);

    // An older database can hold duplicates; those may be cleaned up as long as one label stays.
    private static bool IsOnlySalaryLabel(IEnumerable<FinancialLabel> labels, int id) =>
        labels.Where(label => WellKnownFinancialLabels.IsSalary(label.Name)).Select(label => label.Id).SequenceEqual([id]);

    private async Task RenameInRules(string oldName, string newName, CancellationToken cancellationToken)
    {
        foreach (var rule in await ruleRepository.GetUsingLabel(oldName, cancellationToken))
        {
            if (!TransactionRuleLabelNames.TryRename(rule.ActionsJson, oldName, newName, out var actionsJson))
                continue;

            rule.ActionsJson = actionsJson;
            rule.UpdatedAt = DateTime.UtcNow;
        }

        await ruleRepository.SaveChanges(cancellationToken);
    }
}