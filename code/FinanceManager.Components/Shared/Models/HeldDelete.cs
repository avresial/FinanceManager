namespace FinanceManager.Components.Shared.Models;

/// <summary>A delete the user made that the server may not know about yet.</summary>
internal sealed record HeldDelete(object Key, string Name, Func<Task<string?>> Send, Func<Task>? Deleted);