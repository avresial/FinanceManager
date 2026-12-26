using FinanceManager.Domain.Identity.Entities;

namespace FinanceManager.Domain.Identity.Repositories;

public interface IPasswordResetTokenRepository
{
    Task<bool> TryIssue(PasswordResetToken token, DateTime windowStart, int accountLimit, CancellationToken cancellationToken);
    Task<bool> TryReset(string tokenHash, string password, DateTime now, CancellationToken cancellationToken);
    Task<bool> WasResetSince(int userId, DateTime since, CancellationToken cancellationToken);
}