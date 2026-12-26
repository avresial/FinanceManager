namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>The answer to one change of a label.</summary>
/// <param name="Refusal">The server's own reason; null when it worked or simply failed.</param>
public sealed record LabelSaveResult(bool IsSaved, string? Refusal = null)
{
    public string Problem => Refusal ?? "The server could not do it.";
}