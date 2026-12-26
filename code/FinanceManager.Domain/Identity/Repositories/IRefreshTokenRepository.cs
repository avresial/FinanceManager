using FinanceManager.Domain.Identity.Entities;

namespace FinanceManager.Domain.Identity.Repositories;

public interface IRefreshTokenRepository
{
    Task Add(RefreshToken token);
    Task<bool> TryAddForPassword(RefreshToken token, string password, CancellationToken cancellationToken);
    Task<RefreshToken?> GetByHash(string tokenHash);
    Task Update(RefreshToken token);

    /// <summary>
    /// Atomically revokes one token and inserts its replacement in a single commit, so a rotation can never leave
    /// the old token revoked without a persisted replacement. A request that overlapped another rotation of the same
    /// token gets its own replacement. Returns <c>false</c> when the session has ended since the token was read.
    /// </summary>
    Task<bool> Rotate(RefreshToken revoked, RefreshToken replacement);

    /// <summary>Revokes every still-active token in a family. Used as the theft response when a rotated token is replayed.</summary>
    Task RevokeFamily(Guid familyId, DateTime revokedAt);

}