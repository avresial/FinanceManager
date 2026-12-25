namespace FinanceManager.Components.Shared.Models;

public enum StatusMessageKind
{
    /// <summary>Something worked.</summary>
    Done,
    /// <summary>Something worked and can be taken back; a ring shows how long.</summary>
    Undo,
    /// <summary>Something failed.</summary>
    Problem,
    /// <summary>News about the app that waits behind every other message, such as a new version.</summary>
    Notice
}