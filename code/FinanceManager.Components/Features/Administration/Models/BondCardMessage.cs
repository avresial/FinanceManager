namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>What the card of a bond tells at its foot, and what can be done about it.</summary>
public sealed record BondCardMessage(string Text, bool IsProblem = false, string? ActionName = null, Func<Task>? Action = null)
{
    /// <summary>Unlocks a form whose saving could not be confirmed, once the user has looked at the list.</summary>
    public Func<Task>? EditAgain { get; init; }
}