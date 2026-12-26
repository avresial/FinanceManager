namespace FinanceManager.Application.Assets.Pricing;

/// <param name="Filled">How many of the requested days have a price now.</param>
/// <param name="Asked">Whether a request was sent to the source.</param>
/// <param name="RetryAfter">When a used-up limit frees up soon.</param>
/// <param name="KeepPace">Whether <paramref name="RetryAfter"/> is needed between all requests.</param>
public sealed record MissingDaysAnswer(
    MissingDaysOutcome Outcome, int Filled, bool Asked = false, TimeSpan? RetryAfter = null, bool KeepPace = false);