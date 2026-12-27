using FinanceManager.Application.Shared.Options;
using Microsoft.Extensions.Options;

namespace FinanceManager.Infrastructure.Features.Assets.Providers;

internal sealed class TwelveDataCreditBudget(IOptions<TwelveDataOptions> options)
{
    private readonly Lock _lock = new();
    private readonly Queue<DateTimeOffset> _minuteCredits = new();
    private DateOnly _day = DateOnly.FromDateTime(DateTime.UtcNow);
    private int _dailyCredits;

    public bool TryConsume() => TryConsume(DateTimeOffset.UtcNow);

    internal bool TryConsume(DateTimeOffset now) => TryConsume(now, out _);

    /// <param name="retryAfter">When the next credit of this minute is free; null when the credits of the day are used up.</param>
    internal bool TryConsume(DateTimeOffset now, out TimeSpan? retryAfter)
    {
        retryAfter = null;
        lock (_lock)
        {
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            if (_day != today)
            {
                _day = today;
                _dailyCredits = 0;
            }

            while (_minuteCredits.TryPeek(out var usedAt) && now - usedAt >= TimeSpan.FromMinutes(1))
                _minuteCredits.Dequeue();

            var limits = options.Value;
            if (_dailyCredits >= limits.DailyCreditLimit)
                return false;
            if (_minuteCredits.Count >= limits.PerMinuteCreditLimit)
            {
                retryAfter = _minuteCredits.TryPeek(out var oldest) ? oldest + TimeSpan.FromMinutes(1) - now : null;
                return false;
            }

            _dailyCredits++;
            _minuteCredits.Enqueue(now);
            return true;
        }
    }
}