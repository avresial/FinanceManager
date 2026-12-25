namespace FinanceManager.Components.Shared.Models;

/// <summary>One text in the status bar. Not a record: the same text told again is a new message with its own time.</summary>
public sealed class StatusMessage(StatusMessageKind kind, string text, string? actionName = null, Func<Task>? action = null)
{
    public StatusMessageKind Kind { get; } = kind;
    public string Text { get; } = text;
    /// <summary>What the button says, or null for a message without one.</summary>
    public string? ActionName { get; } = action is null ? null : actionName;

    /// <summary>How long it stays when nobody points at it; null means until it is answered, closed or replaced.</summary>
    public TimeSpan? Duration { get; } = kind switch
    {
        StatusMessageKind.Done when action is null => TimeSpan.FromSeconds(5),
        StatusMessageKind.Undo => TimeSpan.FromSeconds(7),
        StatusMessageKind.Problem when action is null => TimeSpan.FromSeconds(7),
        _ => null
    };

    /// <summary>The button works on the page that told this, so the message leaves together with that page.</summary>
    public bool EndsWithPage { get; init; }

    internal Func<Task>? Action { get; } = action;

    /// <summary>What a problem is about, such as the record that was not deleted. It is no news any more once that worked.</summary>
    internal object? About { get; init; }
}