namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>What the Users page tells after a change. Not a record: the same text told again is a new message with its own time.</summary>
public sealed class UsersNotice(string text, string spot, Func<Task>? undo = null)
{
    public string Text { get; } = text;

    /// <summary>The part of the page the change was made with; it gets the focus back.</summary>
    public string Spot { get; } = spot;

    /// <summary>Takes the change back, if that is possible.</summary>
    public Func<Task>? Undo { get; } = undo;
}