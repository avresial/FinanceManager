using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using System.Diagnostics;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>Resolves missing direct rates through the configured provider chain.</summary>
internal sealed class CurrencyExchangeRateProviderSource(
    IEnumerable<ICurrencyExchangeRateProvider> providers,
    RecentProviderFailures recentFailures) : ICurrencyExchangeRateSource
{
    private const int _maxDatesPerWindow = 60;
    private const int _maxProviderRangeDays = 180;

    /// <summary>
    /// How long a provider may give no answer, retries included, in a lookup without a time limit. It restarts with every answer,
    /// so a long history that keeps arriving is never cut. It is measured on the clock, so it also has to cover the time a busy
    /// server takes to read an answer that has already arrived.
    /// </summary>
    public TimeSpan SilenceLimit { get; init; } = TimeSpan.FromSeconds(10);

    // A provider that fails only after this long, mostly retries, is as costly as a silent one, so it is left out for every pair.
    private bool FailedSlowly(long started) => Stopwatch.GetElapsedTime(started) >= SilenceLimit / 2;

    public async Task<IReadOnlyDictionary<DateTime, CurrencyExchangeRateResolution>> ResolveAsync(
        Currency fromCurrency,
        Currency toCurrency,
        IReadOnlyCollection<DateTime> dates,
        bool reuseCachedMisses,
        CancellationToken ct = default,
        CurrencyExchangeRateResolutionContext? context = null)
    {
        context ??= new CurrencyExchangeRateResolutionContext();
        var orderedDates = dates
            .Select(NormalizeDate)
            .Distinct()
            .OrderBy(date => date)
            .ToList();
        if (orderedDates.Count == 0)
            return new Dictionary<DateTime, CurrencyExchangeRateResolution>();

        if (orderedDates.Count == 1 && reuseCachedMisses)
            return await ResolvePointAsync(fromCurrency, toCurrency, orderedDates[0], context, ct);

        var results = await ResolveProviderRangeAsync(fromCurrency, toCurrency, orderedDates, context, ct);

        return results.ToDictionary(
            pair => pair.Key,
            pair => pair.Value is CurrencyExchangeRateResult.Success
                ? new CurrencyExchangeRateResolution(pair.Value, CurrencyExchangeRateSource.Provider)
                : new CurrencyExchangeRateResolution(pair.Value, CurrencyExchangeRateSource.Unavailable));
    }

    private async Task<IReadOnlyDictionary<DateTime, CurrencyExchangeRateResolution>> ResolvePointAsync(
        Currency fromCurrency,
        Currency toCurrency,
        DateTime date,
        CurrencyExchangeRateResolutionContext context,
        CancellationToken ct)
    {
        var state = new ResolutionState();
        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();
            if (provider.NeverPublishesOn(date) || context.GetOutOfRangeProviders(date).Contains(provider))
                continue;

            var result = recentFailures.IsOut(provider, fromCurrency, toCurrency)
                ? new(CurrencyExchangeRateProviderStatus.Failed)
                : await AskPointAsync(provider, fromCurrency, toCurrency, date, ct);
            if (result.Status == CurrencyExchangeRateProviderStatus.OutOfRange)
            {
                context.GetOutOfRangeProviders(date).Add(provider);
                continue;
            }

            if (result is { Status: CurrencyExchangeRateProviderStatus.Success, Value: decimal rate })
            {
                return new Dictionary<DateTime, CurrencyExchangeRateResolution>
                {
                    [date] = new(new CurrencyExchangeRateResult.Success(rate), CurrencyExchangeRateSource.Provider)
                };
            }

            state.Observe(result, date);
        }

        return new Dictionary<DateTime, CurrencyExchangeRateResolution>
        {
            [date] = new(state.Build(date), CurrencyExchangeRateSource.Unavailable)
        };
    }

    private async Task<Dictionary<DateTime, CurrencyExchangeRateResult>> ResolveProviderRangeAsync(
        Currency fromCurrency,
        Currency toCurrency,
        IReadOnlyList<DateTime> dates,
        CurrencyExchangeRateResolutionContext context,
        CancellationToken ct)
    {
        var results = new Dictionary<DateTime, CurrencyExchangeRateResult>();
        var states = dates.ToDictionary(date => date, _ => new ResolutionState());

        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();
            var unresolvedDates = dates
                .Where(date => !results.ContainsKey(date) && !provider.NeverPublishesOn(date) && !context.GetOutOfRangeProviders(date).Contains(provider))
                .ToList();

            if (unresolvedDates.Count == 0) continue;

            if (context.Limit is ExchangeRateLookupLimit limit)
                await AskWithinLimitAsync(provider, unresolvedDates, limit);
            else
                foreach (var window in SplitIntoWindows(unresolvedDates))
                    await AskUnlessSilentAsync(provider, window);
        }

        foreach (var date in dates)
        {
            if (!results.ContainsKey(date))
                results[date] = states[date].Build(date);
        }

        return results;

        // A provider that stays silent, or fails every day asked, is left out until RecentProviderFailures forgets it.
        async Task AskUnlessSilentAsync(ICurrencyExchangeRateProvider provider, List<DateTime> window)
        {
            if (recentFailures.IsOut(provider, fromCurrency, toCurrency))
            {
                MarkFailed(window);
                return;
            }

            using var silence = CancellationTokenSource.CreateLinkedTokenSource(ct);
            silence.CancelAfter(SilenceLimit);
            var (reached, failedDays) = (false, 0);
            var started = Stopwatch.GetTimestamp();
            try
            {
                (_, failedDays, reached) = await AskAsync(provider, window, silence.Token, silence);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && silence.IsCancellationRequested)
            {
                MarkFailed(window);
            }

            // The caller leaving cancels the silence source too and says nothing about the provider.
            ct.ThrowIfCancellationRequested();
            if (reached) return;

            if (silence.IsCancellationRequested || (failedDays > 0 && FailedSlowly(started)))
                recentFailures.AddOutage(provider);
            // One failing day says little about the provider.
            else if (failedDays > 1)
                recentFailures.AddOutage(provider, fromCurrency, toCurrency);
        }

        // Returns whether the provider answered for the window, how many days in it failed, and whether any answer
        // shows that it was reached: OutOfRange is decided without asking it.
        async Task<(bool Answered, int FailedDays, bool Reached)> AskAsync(
            ICurrencyExchangeRateProvider provider, List<DateTime> window, CancellationToken token, CancellationTokenSource? silence = null)
        {
            token.ThrowIfCancellationRequested();
            var providerResults = provider.RequestsEachDaySeparately
                ? await ResolveDaysAsync(provider, fromCurrency, toCurrency, window, token, silence, SilenceLimit, ct)
                : await provider.GetExchangeRateAsync(fromCurrency, toCurrency, window[0], window[^1], token);
            var resultByDate = providerResults
                .GroupBy(result => NormalizeDate(result.Date))
                .ToDictionary(group => group.Key, group => group.Last().Result);
            var (answered, failedDays, reached) = (false, 0, false);

            foreach (var date in window)
            {
                if (!resultByDate.TryGetValue(date, out var providerResult)) continue;

                if (providerResult.Status == CurrencyExchangeRateProviderStatus.Failed) failedDays++;
                else answered = true;

                reached |= providerResult.Status is not (CurrencyExchangeRateProviderStatus.Failed or CurrencyExchangeRateProviderStatus.OutOfRange);

                if (providerResult.Status == CurrencyExchangeRateProviderStatus.OutOfRange)
                    context.GetOutOfRangeProviders(date).Add(provider);
                else if (providerResult is { Status: CurrencyExchangeRateProviderStatus.Success, Value: decimal rate })
                    results[date] = new CurrencyExchangeRateResult.Success(rate);
                else
                    states[date].Observe(providerResult, date);
            }

            return (answered, failedDays, reached);
        }

        // Half of what is left goes to each provider, so one that does not answer leaves time for the next.
        async Task AskWithinLimitAsync(ICurrencyExchangeRateProvider provider, List<DateTime> unresolvedDates, ExchangeRateLookupLimit limit)
        {
            // Too short a try would report a healthy provider as failing.
            var shortestTry = limit.Total / 10;
            if (limit.Remaining < shortestTry || recentFailures.Contains(provider, fromCurrency, toCurrency))
            {
                MarkFailed(unresolvedDates);
                return;
            }

            var share = limit.Remaining / 2 > shortestTry ? limit.Remaining / 2 : limit.Remaining;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cancellation.CancelAfter(share);
            var started = Stopwatch.GetTimestamp();
            var (anyAnswer, anyFailure) = (false, false);
            // Newest first: when time runs out, the latest rates are the ones that matter most.
            var windows = SplitIntoWindows(unresolvedDates);
            windows.Reverse();
            try
            {
                while (windows.Count > 0)
                {
                    var (answered, failedDays, _) = await AskAsync(provider, windows[0], cancellation.Token);
                    windows.RemoveAt(0);
                    anyAnswer |= answered;
                    anyFailure |= failedDays > 0;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && cancellation.IsCancellationRequested)
            {
                // Some answers mean it works and only needs another load to finish.
                if (!anyAnswer) recentFailures.AddTimeout(provider);
                windows.ForEach(MarkFailed);
            }
            finally
            {
                limit.Spend(Stopwatch.GetElapsedTime(started));
            }

            if (anyFailure) recentFailures.AddFailure(provider, fromCurrency, toCurrency);
        }

        void MarkFailed(List<DateTime> unanswered) =>
            unanswered.ForEach(date => states[date].Observe(new(CurrencyExchangeRateProviderStatus.Failed), date));
    }

    private static List<List<DateTime>> SplitIntoWindows(List<DateTime> dates)
    {
        List<List<DateTime>> windows = [];
        foreach (var date in dates)
        {
            if (windows.Count > 0 && windows[^1].Count < _maxDatesPerWindow && (date - windows[^1][0]).Days < _maxProviderRangeDays)
                windows[^1].Add(date);
            else
                windows.Add([date]);
        }

        return windows;
    }

    private async Task<CurrencyExchangeRateProviderResult> AskPointAsync(
        ICurrencyExchangeRateProvider provider, Currency fromCurrency, Currency toCurrency, DateTime date, CancellationToken ct)
    {
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(ct);
        silence.CancelAfter(SilenceLimit);
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await provider.GetExchangeRateAsync(fromCurrency, toCurrency, date, silence.Token);
            ct.ThrowIfCancellationRequested();
            if (result.Status == CurrencyExchangeRateProviderStatus.Failed && (silence.IsCancellationRequested || FailedSlowly(started)))
                recentFailures.AddOutage(provider);
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && silence.IsCancellationRequested)
        {
            recentFailures.AddOutage(provider);
            return new(CurrencyExchangeRateProviderStatus.Failed);
        }
    }

    // With a silence source, every answer restarts its clock and a day still unanswered when it runs out fails alone,
    // so the days already answered are kept.
    private static async Task<List<(DateTime Date, CurrencyExchangeRateProviderResult Result)>> ResolveDaysAsync(
        ICurrencyExchangeRateProvider provider, Currency fromCurrency, Currency toCurrency, List<DateTime> days, CancellationToken token,
        CancellationTokenSource? silence, TimeSpan silenceLimit, CancellationToken requestToken) =>
        [.. await Task.WhenAll(days.Select(async day =>
        {
            try
            {
                var result = await provider.GetExchangeRateAsync(fromCurrency, toCurrency, day, token);
                if (result.Status is not (CurrencyExchangeRateProviderStatus.Failed or CurrencyExchangeRateProviderStatus.OutOfRange))
                    silence?.CancelAfter(silenceLimit);
                return (day, result);
            }
            catch (OperationCanceledException) when (silence is { IsCancellationRequested: true } && !requestToken.IsCancellationRequested)
            {
                return (day, new CurrencyExchangeRateProviderResult(CurrencyExchangeRateProviderStatus.Failed));
            }
        }))];

    private static DateTime NormalizeDate(DateTime date) =>
        DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);

    private sealed class ResolutionState
    {
        private bool HasFailure { get; set; }

        private DateTime? PendingRetryAtUtc { get; set; }

        public void Observe(CurrencyExchangeRateProviderResult result, DateTime requestedDate)
        {
            if (result.Status == CurrencyExchangeRateProviderStatus.Failed)
                HasFailure = true;

            if (result.Status != CurrencyExchangeRateProviderStatus.NotYetPublished)
                return;

            var retryAtUtc = result.RetryAtUtc ?? requestedDate.Date.AddDays(1);
            PendingRetryAtUtc = PendingRetryAtUtc is null
                ? DateTime.SpecifyKind(retryAtUtc, DateTimeKind.Utc)
                : DateTime.SpecifyKind(
                    retryAtUtc < PendingRetryAtUtc.Value ? retryAtUtc : PendingRetryAtUtc.Value,
                    DateTimeKind.Utc);
        }

        public CurrencyExchangeRateResult Build(DateTime requestedDate)
        {
            if (PendingRetryAtUtc is DateTime retryAtUtc)
                return new CurrencyExchangeRateResult.NotYetPublished(requestedDate, retryAtUtc);

            return HasFailure
                ? new CurrencyExchangeRateResult.Failed()
                : new CurrencyExchangeRateResult.NotFound();
        }
    }
}