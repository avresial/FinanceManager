namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>A change that is on its way to the server.</summary>
/// <param name="Message">What changed; null when the page itself says enough.</param>
/// <param name="Saved">Ends when it is saved, with null, or with what to tell the user when it was not.</param>
/// <param name="Undo">Reverses it; null when that is not possible.</param>
/// <param name="Retry">Reapplies the same operation to the latest confirmed state.</param>
public sealed record AiChange(string? Message, Task<string?> Saved, Func<AiChange?>? Undo = null, Func<AiChange>? Retry = null);