namespace FinanceManager.Domain.Identity.Services;

public interface IPasswordResetService
{
    Task<string?> RequestReset(string login, CancellationToken cancellationToken = default);

    /// <summary>Takes back a link whose mail could not be sent, so the failure does not use up the account limit.</summary>
    Task DiscardReset(string rawToken, CancellationToken cancellationToken = default);
    Task<bool> ResetPassword(string rawToken, string newPassword, CancellationToken cancellationToken = default);
}