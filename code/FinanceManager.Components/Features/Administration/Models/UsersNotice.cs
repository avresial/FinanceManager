namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>What the Users page tells after a change.</summary>
/// <param name="Spot">The part of the page the change was made with; it gets the focus back.</param>
/// <param name="Undo">Takes the change back, if that is possible.</param>
public sealed record UsersNotice(string Text, string Spot, Func<Task>? Undo = null);