using FinanceManager.Domain.Identity.Entities;

namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>What the Users page tells after a change. Not a record: the same text told again is a new message with its own time.</summary>
public sealed class UsersNotice(UserDetails user, string text, string spot, Func<Task>? undo = null)
{
    /// <summary>Whom the change is about.</summary>
    public UserDetails User { get; } = user;

    /// <summary>The part of the card the change was made with; it gets the focus back while the card is open.</summary>
    public string Spot { get; } = spot;

    /// <summary>Takes the change back, if that is possible.</summary>
    public Func<Task>? Undo { get; } = undo;

    /// <summary>Beside the card of somebody else, or of nobody, the text names the user.</summary>
    public string TextBeside(UserDetails? open) => User == open || text.Contains(User.Login, StringComparison.Ordinal) ? text : $"{User.Login}: {text}";
}