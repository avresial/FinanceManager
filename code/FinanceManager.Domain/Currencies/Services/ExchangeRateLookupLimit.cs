namespace FinanceManager.Domain.Currencies.Services;

/// <summary>
/// The time exchange-rate providers may take in total, shared by every lookup it is passed to. Reading stored rates does not
/// count. Used by one request at a time.
/// </summary>
public sealed class ExchangeRateLookupLimit(TimeSpan total)
{
    public TimeSpan Total { get; } = total;

    public TimeSpan Remaining { get; private set; } = total;

    public void Spend(TimeSpan elapsed) => Remaining = elapsed < Remaining ? Remaining - elapsed : TimeSpan.Zero;
}