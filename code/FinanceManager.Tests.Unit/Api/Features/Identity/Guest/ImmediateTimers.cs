namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

/// <summary>Every timer created on this clock is due at once.</summary>
internal sealed class ImmediateTimers : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(callback, state, TimeSpan.Zero, period);
}