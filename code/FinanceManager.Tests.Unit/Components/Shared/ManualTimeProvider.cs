namespace FinanceManager.Tests.Unit.Components.Shared;

/// <summary>A clock that only moves when the test says so. Timers that are due run inside <see cref="Advance"/>.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private readonly List<TaskCompletionSource> _timerWaiters = [];
    private long _milliseconds;

    public override long TimestampFrequency => 1000;

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _milliseconds;
        }
    }

    /// <summary>
    /// Returns a task that completes when the next timer is registered. Capture it before
    /// the action that creates the timer, then await it before advancing simulated time.
    /// </summary>
    public Task WaitForNextTimerAsync()
    {
        var waiter = new TaskCompletionSource();
        lock (_gate)
        {
            _timerWaiters.Add(waiter);
        }
        return waiter.Task;
    }

    public void Advance(int milliseconds)
    {
        var end = GetTimestamp() + milliseconds;
        while (true)
        {
            ManualTimer? next;
            lock (_gate)
            {
                next = _timers.Where(timer => timer.Due <= end).MinBy(timer => timer.Due);
                if (next is null)
                {
                    _milliseconds = end;
                    break;
                }
                _milliseconds = Math.Max(_milliseconds, next.Due);
                _timers.Remove(next);
            }
            next.Run();
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    // Runs once: nothing here repeats.
    private sealed class ManualTimer(ManualTimeProvider clock, TimerCallback callback, object? state) : ITimer
    {
        public long Due { get; private set; }

        public void Run() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                clock._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan) return true;
                Due = clock._milliseconds + (long)dueTime.TotalMilliseconds;
                clock._timers.Add(this);
                foreach (var waiter in clock._timerWaiters)
                {
                    waiter.SetResult();
                }
                clock._timerWaiters.Clear();
            }
            return true;
        }

        public void Dispose()
        {
            lock (clock._gate)
            {
                clock._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}