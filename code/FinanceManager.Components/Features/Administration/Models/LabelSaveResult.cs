namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>The answer to one change of a label.</summary>
/// <param name="Refusal">The server's own reason; null when it worked or simply failed.</param>
/// <param name="IsChangedMeanwhile">Refused because the value it was to replace is not stored any more.</param>
public sealed record LabelSaveResult(bool IsSaved, string? Refusal = null, bool IsChangedMeanwhile = false)
{
    public string Problem => Refusal ?? "The server could not do it.";
}