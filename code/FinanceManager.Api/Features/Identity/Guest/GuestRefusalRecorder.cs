using FinanceManager.Application.Shared.Diagnostics;

namespace FinanceManager.Api.Features.Identity.Guest;

/// <summary>Counts refused demo visitors and logs once when refusals start.</summary>
public sealed class GuestRefusalRecorder(TimeProvider timeProvider, ILogger<GuestRefusalRecorder> logger)
{
    // Refusals closer together than this belong to the same episode and are not logged again.
    private static readonly TimeSpan _quietPeriod = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private DateTimeOffset? _lastRefusal;

    public void Record(GuestRefusalReason reason)
    {
        var reasonName = reason == GuestRefusalReason.Full ? "full" : "busy";
        FinanceManagerTelemetry.GuestSessionsRefused.Add(1, new KeyValuePair<string, object?>("reason", reasonName));

        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            var startsEpisode = _lastRefusal is not DateTimeOffset last || now - last >= _quietPeriod;
            _lastRefusal = now;
            if (!startsEpisode) return;
        }

        logger.LogWarning("Started refusing new demo sessions. Reason: {Reason}.", reasonName);
    }
}