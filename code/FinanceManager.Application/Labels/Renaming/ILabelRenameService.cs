namespace FinanceManager.Application.Labels.Renaming;

public interface ILabelRenameService
{
    /// <summary>
    /// Renames a label together with the transaction rules of all users that name it: both are stored or neither.
    /// Returns false when nothing was renamed.
    /// </summary>
    Task<bool> Rename(int labelId, string newName, CancellationToken cancellationToken = default);
}