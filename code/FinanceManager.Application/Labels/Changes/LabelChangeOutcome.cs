namespace FinanceManager.Application.Labels.Changes;

public enum LabelChangeOutcome
{
    /// <summary>Stored.</summary>
    Saved,
    /// <summary>Nothing was stored: the label is gone or already was like that.</summary>
    NotSaved,
    /// <summary>The value the caller expected to replace is not stored any more.</summary>
    ChangedMeanwhile,
    /// <summary>It would leave no Salary label.</summary>
    LastSalaryLabel,
    NameTaken
}