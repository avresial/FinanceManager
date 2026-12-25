using FinanceManager.Application.Shared.Persistence;
using FinanceManager.Application.TransactionRules;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.TransactionRules.Repositories;

namespace FinanceManager.Application.Labels.Renaming;

public sealed class LabelRenameService(
    IFinancialLabelsRepository labelsRepository,
    ITransactionRuleRepository ruleRepository,
    IAtomicOperation atomicOperation) : ILabelRenameService
{
    public Task<bool> Rename(int labelId, string newName, CancellationToken cancellationToken = default) =>
        atomicOperation.ExecuteRepeatableReadAsync(async token =>
        {
            var labels = await labelsRepository.GetLabels(token).ToListAsync(token);
            if (labels.SingleOrDefault(label => label.Id == labelId) is not FinancialLabel renamed)
                return false;

            // Older databases can hold duplicate names; rules mean the one with the lowest id.
            var oldName = renamed.Name;
            var usedByRules = FinancialLabelNames.ByName(labels)[oldName].Id == labelId;
            if (!await labelsRepository.UpdateName(labelId, newName, token))
                return false;

            if (usedByRules)
                await RenameInRules(oldName, newName, token);

            return true;
        }, cancellationToken);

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