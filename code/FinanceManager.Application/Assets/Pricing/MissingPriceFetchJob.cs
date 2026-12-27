using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Threading.Channels;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>
/// Asks one source again for missing days, one run at a time. The run lives in memory: a restart ends it, the saved prices
/// stay, and a new run asks only for the days that are still missing.
/// </summary>
public sealed class MissingPriceFetchJob(
    IServiceScopeFactory scopes, PriceUpdateTurn turn, TimeProvider clock, ILogger<MissingPriceFetchJob> logger)
{
    // A limit that frees up soon is waited for. If the source still refuses after this many waits, the run ends.
    private const int _maxWaitsPerListing = 3;

    // One symbol can fail by itself; this many different ones in a row mean that the source does not work.
    private const int _maxFailuresInRow = 5;

    // The group can hold some symbols the source does not serve; this many in a row mean that it refuses everything.
    private const int _maxRefusalsInRow = 20;

    private readonly Lock _lock = new();
    private readonly Channel<MissingPriceFetchRun> _queue = Channel.CreateUnbounded<MissingPriceFetchRun>();
    private MissingPriceFetchRun? _run;

    /// <summary>The active run, or the last one since the server started.</summary>
    public MissingPriceFetchStatus? Current
    {
        get { lock (_lock) return _run?.Read(); }
    }

    public async Task<MissingPriceFetchStart> StartAsync(MissingPriceFetchRequest request, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (Validate(request, today) is string error) return new(null, error);
        if (IsActive()) return Busy();

        await using var scope = scopes.CreateAsyncScope();
        if (await CheckSourceAsync(scope.ServiceProvider, request.Provider, ct) is string sourceError) return new(null, sourceError);

        var listings = request.ListingIds.ToHashSet();
        var days = request.Days?.ToHashSet();
        var report = await scope.ServiceProvider.GetRequiredService<MissingPriceService>().ReadMonth(request.Month, today, ct);
        var plan = report.Groups
            .Where(group => request.SourceGroup is null
                || (group.Cause == MissingPriceCause.SourceGaveNoPrice && group.Provider == request.SourceGroup))
            .SelectMany(group => group.Days)
            .Where(gap => listings.Contains(gap.ListingId) && days?.Contains(gap.Day) != false)
            .GroupBy(gap => gap.ListingId, gap => gap.Day)
            .OrderBy(listing => listing.Key)
            .Select(listing => (listing.Key, listing.Order().ToArray()))
            .ToList();
        if (plan.Count == 0) return new(null, "These listings have no missing price in the chosen period.");

        lock (_lock)
        {
            if (_run is { Finished.IsCompleted: false }) return Busy();
            _run = new(request.Month, request.Provider, plan, clock.GetUtcNow());
            _queue.Writer.TryWrite(_run);
            return new(_run.Read());
        }
    }

    /// <summary>Stops the run and returns its last status, or null when it is not the active or last run.</summary>
    public async Task<MissingPriceFetchStatus?> StopAsync(Guid id, CancellationToken ct)
    {
        MissingPriceFetchRun? run;
        lock (_lock) run = _run;
        if (run?.Id != id) return null;

        run.Stop();
        await run.Finished.WaitAsync(ct);
        return run.Read();
    }

    /// <summary>Carries out the started runs until the server stops.</summary>
    public async Task WorkAsync(CancellationToken stopping)
    {
        await foreach (var run in _queue.Reader.ReadAllAsync(stopping))
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopping, run.StopRequested);
            try
            {
                var problem = await FetchAsync(run, stop.Token);
                run.Finish(problem is null ? MissingPriceFetchState.Completed : MissingPriceFetchState.EndedEarly, problem, clock.GetUtcNow());
            }
            catch (Exception exception) when (stop.IsCancellationRequested)
            {
                logger.LogDebug(exception, "Fetching missing prices was stopped.");
                run.Finish(MissingPriceFetchState.Stopped, null, clock.GetUtcNow());
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Fetching missing prices failed.");
                run.Finish(MissingPriceFetchState.EndedEarly, "The run failed. Start it again to fetch the days that are left.", clock.GetUtcNow());
            }

            var status = run.Read();
            logger.LogInformation(
                "Fetching missing prices from {Provider} for {Month:yyyy-MM} ended as {State}: {Filled} filled, {Missing} still missing, {Failed} failed of {Total} days.",
                status.Provider, status.Month, status.State, status.FilledDays, status.StillMissingDays, status.FailedDays, status.TotalDays);
        }
    }

    /// <summary>Returns why the run ended before the last listing, or null when all were handled.</summary>
    private async Task<string?> FetchAsync(MissingPriceFetchRun run, CancellationToken ct)
    {
        var failuresInRow = 0;
        var refusalsInRow = 0;
        var pace = TimeSpan.Zero;
        var asked = false;
        foreach (var (listingId, days) in run.Plan)
        {
            if (failuresInRow == _maxFailuresInRow) return $"{run.Provider} failed {_maxFailuresInRow} times in a row.";
            if (refusalsInRow == _maxRefusalsInRow) return $"{run.Provider} refused {_maxRefusalsInRow} symbols in a row.";

            // Without this pause every second request would be refused and still count towards the daily limit.
            if (asked && pace > TimeSpan.Zero) await Task.Delay(pace, clock, ct);

            var answer = await AskAsync(run, listingId, days, ct);
            for (var waits = 0; answer is { Outcome: MissingDaysOutcome.LimitReached, RetryAfter: TimeSpan wait }; waits++)
            {
                if (waits == _maxWaitsPerListing) break;
                if (answer.KeepPace) pace = wait;
                run.Wait($"The request limit of {run.Provider} is reached.", clock.GetUtcNow() + wait);
                await Task.Delay(wait, clock, ct);
                run.Resume();
                answer = await AskAsync(run, listingId, days, ct);
            }

            if (answer.Outcome == MissingDaysOutcome.LimitReached) return $"The request limit of {run.Provider} is used up. Try again later.";
            if (answer.Outcome == MissingDaysOutcome.SourceUnavailable) return $"{run.Provider} is switched off or has no key.";

            asked = answer.Asked;
            run.Add(days.Length, answer.Filled, Explain(answer.Outcome));
            if (!answer.Asked) continue;
            failuresInRow = answer.Outcome == MissingDaysOutcome.SourceFailed ? failuresInRow + 1 : 0;
            refusalsInRow = answer.Outcome == MissingDaysOutcome.SymbolRejected ? refusalsInRow + 1 : 0;
        }

        return null;
    }

    private async Task<MissingDaysAnswer> AskAsync(MissingPriceFetchRun run, long listingId, DateOnly[] days, CancellationToken ct)
    {
        MissingDaysAnswer answer = new(MissingDaysOutcome.Changed, 0);

        // The turn is taken per listing, so the regular price update never waits for more than one request of this run.
        if (turn.IsTaken) run.Wait("The regular price update is running.", null);
        await turn.RunAsync(async () =>
        {
            run.Resume();

            // A scope per listing keeps the change tracker small.
            await using var scope = scopes.CreateAsyncScope();
            var listing = await scope.ServiceProvider.GetRequiredService<IAssetListingRepository>().Get(listingId, ct);
            if (listing is not null)
                answer = await scope.ServiceProvider.GetRequiredService<IPriceQuoteIngestionService>().FetchMissingDaysAsync(listing, run.Provider, days, ct);
        }, ct);
        return answer;
    }

    private static string? Explain(MissingDaysOutcome outcome) => outcome switch
    {
        MissingDaysOutcome.NoSymbol => "The listing has no enabled symbol for this source.",
        MissingDaysOutcome.NoCurrency => "The listing has no currency.",
        MissingDaysOutcome.FailedRecently => "The symbol failed less than 15 minutes ago.",
        MissingDaysOutcome.SymbolRejected => "The source does not serve the symbol.",
        MissingDaysOutcome.SourceFailed => "The source did not answer.",
        MissingDaysOutcome.Changed => "The listing or its source changed during the run.",
        _ => null
    };

    private static string? Validate(MissingPriceFetchRequest request, DateOnly today)
    {
        if (request.Month.Day != 1 || request.Month > today) return "Send the first day of the current or a past month.";
        if (request.ListingIds is not { Count: > 0 and <= MissingPriceFetchRequest.MaxListings } || request.ListingIds.Any(id => id <= 0))
            return $"Send between 1 and {MissingPriceFetchRequest.MaxListings} listings.";
        if (request.Days is IReadOnlyList<DateOnly> days && (days.Count is 0 or > 31 || days.Any(day => day.Year != request.Month.Year || day.Month != request.Month.Month)))
            return "Send between 1 and 31 days of the requested month, or leave the days out.";
        return null;
    }

    private static async Task<string?> CheckSourceAsync(IServiceProvider services, MarketDataProvider provider, CancellationToken ct)
    {
        if (services.GetRequiredService<IStockPriceSource>().GetPriority(provider) == int.MaxValue) return "This source cannot be asked for prices.";

        var config = await services.GetRequiredService<IExternalServiceConfigService>().GetServiceAsync(provider.ToString(), ct);
        return config.IsEnabled && !string.IsNullOrWhiteSpace(config.ApiKey) ? null : $"{provider} is switched off or has no key.";
    }

    private bool IsActive()
    {
        lock (_lock) return _run is { Finished.IsCompleted: false };
    }

    private static MissingPriceFetchStart Busy() => new(null, "Missing prices are already being fetched. Wait for that run or stop it.", IsBusy: true);
}