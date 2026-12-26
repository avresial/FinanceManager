namespace FinanceManager.Components.Features.Identity.Models;

/// <summary>One line in the list of a <c>SettingPicker</c>.</summary>
public sealed record SettingOption(string Text, string? Detail, bool IsCurrent, Func<Task> Choose);