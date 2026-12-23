namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>A change the page already shows and still has to save.</summary>
/// <param name="Message">What changed; null when the page itself says enough.</param>
/// <param name="SaveAsync">Saves it. Returns null, or what to tell the user; the page is then back in the saved state.</param>
/// <param name="Undo">Reverses it; null when that is not possible.</param>
public sealed record AiChange(string? Message, Func<Task<string?>> SaveAsync, Func<AiChange?>? Undo = null);