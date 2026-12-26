using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Identity.Repositories;

public class RefreshTokenRepository(AppDbContext context) : IRefreshTokenRepository
{
    public async Task Add(RefreshToken token)
    {
        await context.RefreshTokens.AddAsync(token);
        await context.SaveChangesAsync();
    }

    public Task<bool> TryAddForPassword(RefreshToken token, string password, CancellationToken cancellationToken) =>
        UserWriteLock.Execute(context, token.UserId, async () =>
        {
            var currentPassword = await context.Users.Where(x => x.Id == token.UserId)
                .Select(x => x.Password).SingleOrDefaultAsync(cancellationToken);
            if (!string.Equals(currentPassword, password, StringComparison.Ordinal))
                return false;

            context.RefreshTokens.Add(token);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task<RefreshToken?> GetByHash(string tokenHash) =>
        context.RefreshTokens.FirstOrDefaultAsync(x => x.TokenHash == tokenHash);

    public Task<bool> Rotate(RefreshToken revoked, RefreshToken replacement) =>
        UserWriteLock.Execute(context, revoked.UserId, async () =>
        {
            var stored = await context.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(x => x.Id == revoked.Id);
            if (stored is { RevokedAt: null })
            {
                context.RefreshTokens.Update(revoked);
            }
            else
            {
                // The winner's link to its replacement must stay as stored.
                context.Entry(revoked).State = EntityState.Detached;

                // The caller read this token as active, so another request rotated it in the meantime: two tabs
                // refreshing at once. Both keep a session, but only while the winner's replacement is still active.
                // A password reset, a password change or a sign-out has revoked that one too.
                if (stored?.ReplacedByTokenHash is not string winner ||
                    !await context.RefreshTokens.AnyAsync(x => x.TokenHash == winner && x.RevokedAt == null))
                    return false;
            }

            context.RefreshTokens.Add(replacement);
            await context.SaveChangesAsync();
            return true;
        });

    // Locked like a rotation, so a refresh that is running cannot add a token this would miss.
    public Task RevokeFamily(int userId, Guid familyId, DateTime revokedAt) =>
        UserWriteLock.Execute(context, userId, async () =>
        {
            var familyTokens = await context.RefreshTokens
                .Where(x => x.FamilyId == familyId && x.RevokedAt == null)
                .ToListAsync();
            foreach (var token in familyTokens)
                token.RevokedAt = revokedAt;

            await context.SaveChangesAsync();
            return true;
        });

}