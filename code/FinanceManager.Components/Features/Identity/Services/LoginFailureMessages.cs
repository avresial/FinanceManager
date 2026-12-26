using FinanceManager.Domain.Identity.Services;

namespace FinanceManager.Components.Features.Identity.Services;

/// <summary>What a visitor is told when opening the demo fails.</summary>
public static class LoginFailureMessages
{
    public static string Demo(LoginResult result) => result.Status switch
    {
        LoginResultStatus.DemoUnavailable => $"The demo is busy right now. Please try again {When(result.RetryAfter)}.",
        LoginResultStatus.RateLimited => $"Too many attempts. Please try again {When(result.RetryAfter)}.",
        _ => "The demo could not be opened. Please try again.",
    };

    private static string When(TimeSpan? retryAfter)
    {
        if (retryAfter is not TimeSpan wait || wait <= TimeSpan.Zero) return "in a moment";
        if (wait < TimeSpan.FromMinutes(1)) return "in a few seconds";

        var minutes = (int)Math.Ceiling(wait.TotalMinutes);
        return minutes == 1 ? "in about 1 minute" : $"in about {minutes} minutes";
    }
}