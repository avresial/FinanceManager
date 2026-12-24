namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>What the card of a bond tells at its foot, and what can be done about it.</summary>
public sealed record BondCardMessage(string Text, bool IsProblem = false, string? ActionName = null, Func<Task>? Action = null);