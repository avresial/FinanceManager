namespace FinanceManager.Application.Labels.Changes;

/// <summary>
/// Changes and removes labels. Each call checks and writes as one step, so of two calls at once the second sees what the first stored.
/// </summary>
public interface ILabelChangeService
{
    /// <summary>Renames the label, also in the transaction rules that name it.</summary>
    /// <param name="expectedName">When given, the label is renamed only while it still has exactly this name.</param>
    Task<LabelChangeResult> Rename(int labelId, string newName, string? expectedName = null, CancellationToken cancellationToken = default);

    Task<LabelChangeResult> Delete(int labelId, CancellationToken cancellationToken = default);

    /// <summary>Sets a classification. <paramref name="kind"/> and <paramref name="value"/> must already be normalized.</summary>
    /// <param name="expectedValue">When given, the value is set only while the label still has this one.</param>
    Task<LabelChangeResult> Classify(int labelId, string kind, string value, string? expectedValue = null, CancellationToken cancellationToken = default);
}