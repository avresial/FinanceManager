namespace FinanceManager.Infrastructure.Features.MoneyFlow.Providers;

/// <summary>
/// Keeps the whole published inflation index in memory and lets all callers share one download of it. A download that gave
/// nothing is remembered only briefly, so an outage is not waited for by every chart and the figures come back by themselves.
/// </summary>
public sealed class EurostatInflationIndexCache(TimeProvider clock)
{
    // A new month must show within a day of its publication.
    private static readonly TimeSpan _lifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan _failureLifetime = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private Task<(IReadOnlyDictionary<DateTime, decimal> Series, DateTimeOffset ExpiresAt)>? _download;

    /// <param name="download">Must not depend on the caller's cancellation token, because other callers wait for it too.</param>
    public async Task<IReadOnlyDictionary<DateTime, decimal>> GetAsync(
        Func<Task<IReadOnlyDictionary<DateTime, decimal>>> download,
        CancellationToken cancellationToken)
    {
        Task<(IReadOnlyDictionary<DateTime, decimal> Series, DateTimeOffset ExpiresAt)> current;
        lock (_gate)
        {
            if (_download is null || IsStale(_download))
                _download = DownloadAsync(download);
            current = _download;
        }

        return (await current.WaitAsync(cancellationToken)).Series;
    }

    private bool IsStale(Task<(IReadOnlyDictionary<DateTime, decimal> Series, DateTimeOffset ExpiresAt)> download) =>
        download.IsCompleted && (!download.IsCompletedSuccessfully || clock.GetUtcNow() >= download.Result.ExpiresAt);

    private async Task<(IReadOnlyDictionary<DateTime, decimal> Series, DateTimeOffset ExpiresAt)> DownloadAsync(
        Func<Task<IReadOnlyDictionary<DateTime, decimal>>> download)
    {
        var series = await download();
        return (series, clock.GetUtcNow() + (series.Count > 0 ? _lifetime : _failureLifetime));
    }
}