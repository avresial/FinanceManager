using FinanceManager.Domain.Identity.Entities;

namespace FinanceManager.Domain.Identity.Repositories;

public interface IPasswordResetTokenRepository
{
    Task<bool> TryIssue(PasswordResetToken token, DateTime windowStart, int accountLimit, CancellationToken cancellationToken);

    /// <summary>Removes an unused token whose mail was not delivered, so it does not count towards the account limit.</summary>
    Task Discard(string tokenHash, CancellationToken cancellationToken);
    Task<bool> TryReset(string tokenHash, string password, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// Changes the password in the same order of writes as a reset, and ends all sessions, MCP grants and open reset
    /// links of the account. When present, <paramref name="verifyCurrentPassword"/> checks the latest stored hash under the lock.
    /// </summary>
    Task<bool> TryChangePassword(int userId, Func<string, bool>? verifyCurrentPassword, string newPassword, CancellationToken cancellationToken);

    /// <summary>Whether the password was reset or changed at or after <paramref name="since"/>, read from the database.</summary>
    Task<bool> WasPasswordChangedSince(int userId, DateTime since, CancellationToken cancellationToken);
}