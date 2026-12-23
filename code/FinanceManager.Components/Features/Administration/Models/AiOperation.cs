namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>One change the user made, until it is saved. It says what to do, not what the outcome is, so it can be
/// applied to whatever is saved by the time its turn comes.</summary>
/// <param name="Apply">Makes the change; nothing happens where it is already made.</param>
/// <param name="Explain">What to tell the user when it was not saved, given what is saved now.</param>
public sealed record AiOperation(Func<AiProvidersState, AiProvidersState> Apply, Func<AiProvidersState, string> Explain)
{
    /// <summary>A move can be saved together with the one after it.</summary>
    public bool IsMove { get; init; }

    /// <summary>Whether the page shows it before it is saved.</summary>
    public bool ShowsAtOnce { get; init; } = true;

    /// <summary>Returns why it is no longer possible when its turn comes, or null.</summary>
    public Func<AiProvidersState, string?>? Refuse { get; init; }

    /// <summary>The change this one undoes. If that one was not saved, there is nothing to undo.</summary>
    public AiOperation? Undoes { get; init; }

    public bool HasFailed { get; set; }

    /// <summary>A provider's new key. The page only knows whether there is one, so the state cannot carry it.</summary>
    public (string Provider, string Value)? NewApiKey { get; init; }
}