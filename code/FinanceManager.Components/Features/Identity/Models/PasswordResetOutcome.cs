namespace FinanceManager.Components.Features.Identity.Models;

/// <summary>How a reset-password submission ended, as far as the page needs to tell apart.</summary>
public enum PasswordResetOutcome
{
    Succeeded,

    /// <summary>The link was never valid, has expired, or was already used. The user must ask for a new one.</summary>
    InvalidOrExpired,

    /// <summary>Anything else, such as a server or network problem. The same link may still work later.</summary>
    Failed,
}