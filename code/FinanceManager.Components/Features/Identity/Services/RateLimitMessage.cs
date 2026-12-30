namespace FinanceManager.Components.Features.Identity.Services;

/// <summary>What a visitor is told after too many sign-in or sign-up attempts.</summary>
public static class RateLimitMessage
{
    public static string Describe(TimeSpan? retryAfter)
    {
        // Only quote a countdown when the server actually told us how long to wait; otherwise stay generic rather
        // than inventing a "1 second" from a missing/zero Retry-After.
        if (retryAfter is not TimeSpan wait || wait <= TimeSpan.Zero)
            return "Too many attempts. Please wait a moment and try again.";

        var seconds = (int)Math.Ceiling(wait.TotalSeconds);
        return $"Too many attempts. Please try again in {seconds} second{(seconds == 1 ? "" : "s")}.";
    }
}