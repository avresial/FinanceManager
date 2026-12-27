using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>Progress of one run. The worker writes it while requests read it.</summary>
internal sealed class MissingPriceFetchRun(
    DateOnly month, MarketDataProvider provider, IReadOnlyList<(long ListingId, DateOnly[] Days)> plan, DateTimeOffset startedAt)
{
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, int> _problems = [];
    private MissingPriceFetchState _state = MissingPriceFetchState.Running;
    private DateTimeOffset? _finishedAt;
    private DateTimeOffset? _waitingUntil;
    private string? _message;
    private int _listings;
    private int _filled;
    private int _stillMissing;
    private int _failed;

    public Guid Id { get; } = Guid.NewGuid();
    public MarketDataProvider Provider => provider;
    public IReadOnlyList<(long ListingId, DateOnly[] Days)> Plan => plan;
    public CancellationToken StopRequested => _stop.Token;
    public Task Finished => _finished.Task;

    public MissingPriceFetchStatus Read()
    {
        lock (_lock)
        {
            return new(Id, month, provider, _state, startedAt, _finishedAt, _waitingUntil, _message, plan.Count, _listings,
                plan.Sum(listing => listing.Days.Length), _filled, _stillMissing, _failed,
                [.. _problems.OrderByDescending(problem => problem.Value).Select(problem => new MissingPriceFetchProblem(problem.Key, problem.Value))]);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (_finishedAt is not null) return;
            (_state, _waitingUntil, _message) = (MissingPriceFetchState.Stopping, null, null);
        }

        _stop.Cancel();
    }

    public void Wait(string reason, DateTimeOffset? until) => Continue(MissingPriceFetchState.Waiting, reason, until);

    public void Resume() => Continue(MissingPriceFetchState.Running, null, null);

    /// <summary>Counts the days of one listing. Days without a price are failed when there is a problem, and still missing otherwise.</summary>
    public void Add(int days, int filled, string? problem)
    {
        lock (_lock)
        {
            _listings++;
            _filled += filled;
            var without = days - filled;
            if (problem is null)
            {
                _stillMissing += without;
            }
            else if (without > 0)
            {
                _failed += without;
                _problems[problem] = _problems.GetValueOrDefault(problem) + without;
            }
        }
    }

    public void Finish(MissingPriceFetchState state, string? message, DateTimeOffset at)
    {
        lock (_lock)
        {
            (_state, _message, _waitingUntil, _finishedAt) = (state, message, null, at);
            _finished.TrySetResult();
        }
    }

    private void Continue(MissingPriceFetchState state, string? message, DateTimeOffset? until)
    {
        lock (_lock)
        {
            if (_state == MissingPriceFetchState.Stopping) return;
            (_state, _message, _waitingUntil) = (state, message, until);
        }
    }
}