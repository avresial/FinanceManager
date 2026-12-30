namespace FinanceManager.Application.Alerts.Services;

public static class AlertPostCommitExtensions
{
    /// <summary>A failed check is logged by FinancialAlertService. The write has already committed and must not be retried.</summary>
    public static async Task CheckAfterWriteAsync(this IFinancialAlertService service, int userId, CancellationToken cancellationToken)
    {
        try
        {
            await service.EvaluateAlertsAsync(userId, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Best effort only after a successful write. A timeout inside the check also surfaces as a cancellation nobody asked for.
        }
    }
}