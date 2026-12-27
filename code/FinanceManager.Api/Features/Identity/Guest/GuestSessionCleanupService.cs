namespace FinanceManager.Api.Features.Identity.Guest;

internal sealed class GuestSessionCleanupService(
    GuestSessionReleaser releaser,
    TimeProvider timeProvider,
    ILogger<GuestSessionCleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan _sweepInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_sweepInterval, timeProvider);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                releaser.ReleaseExpired();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Guest session cleanup sweep failed.");
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException ex)
            {
                logger.LogDebug(ex, "Guest session cleanup timer cancelled during application shutdown.");
                return;
            }
        }
    }
}