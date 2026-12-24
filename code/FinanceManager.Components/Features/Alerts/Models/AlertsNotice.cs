namespace FinanceManager.Components.Features.Alerts.Models;

/// <summary>One short message at the bottom of the page. One with an action stays until it is used or closed.</summary>
public sealed record AlertsNotice(string Text, string? ActionText = null, Func<Task>? Action = null);