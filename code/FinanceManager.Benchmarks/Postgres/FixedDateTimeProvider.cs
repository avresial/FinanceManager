using FinanceManager.Domain.Shared.Services;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>One moment for the whole comparison, so alerts give the same result even when a run crosses midnight.</summary>
internal sealed class FixedDateTimeProvider(DateTime utcNow) : IDateTimeProvider
{
    public DateTime UtcNow { get; } = utcNow;
}