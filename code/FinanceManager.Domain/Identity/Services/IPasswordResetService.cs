namespace FinanceManager.Domain.Identity.Services;

public interface IPasswordResetService
{
    Task<string?> RequestReset(string login, CancellationToken cancellationToken = default);
    Task<bool> ResetPassword(string rawToken, string newPassword, CancellationToken cancellationToken = default);
}