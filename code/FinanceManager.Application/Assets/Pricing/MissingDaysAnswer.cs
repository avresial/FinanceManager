namespace FinanceManager.Application.Assets.Pricing;

/// <param name="Filled">How many of the requested days have a price now.</param>
/// <param name="RetryAfter">When a used-up limit frees up soon.</param>
public sealed record MissingDaysAnswer(MissingDaysOutcome Outcome, int Filled, TimeSpan? RetryAfter = null);