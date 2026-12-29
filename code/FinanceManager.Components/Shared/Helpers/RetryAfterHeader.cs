namespace FinanceManager.Components.Shared.Helpers;

public static class RetryAfterHeader
{
    /// <summary>How long the server asks to wait; zero when it does not say.</summary>
    public static TimeSpan GetRetryAfter(this HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is TimeSpan delta)
            return delta;
        if (retryAfter?.Date is DateTimeOffset date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
        return TimeSpan.Zero;
    }
}