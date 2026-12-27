namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

/// <summary>A timer that fires only when the test says so.</summary>
internal sealed class ManualTimers : TimeProvider
{
    private Action? _tick;

    public TimeSpan Period { get; private set; }

    public void Tick() => _tick!();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        _tick = () => callback(state);
        Period = period;
        return System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }
}