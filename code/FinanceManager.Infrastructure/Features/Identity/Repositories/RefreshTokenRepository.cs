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

    public async Task Update(RefreshToken token)
    {
        context.RefreshTokens.Update(token);
        await context.SaveChangesAsync();
    }

    public Task<bool> Rotate(RefreshToken revoked, RefreshToken replacement) =>
        UserWriteLock.Execute(context, revoked.UserId, async () =>
        {
            var stillActive = await context.RefreshTokens.AsNoTracking()
                .AnyAsync(x => x.Id == revoked.Id && x.RevokedAt == null);
            if (!stillActive)
            {
                // A failed rotation must not leave the attempted replacement on the tracked token.
                context.Entry(revoked).State = EntityState.Detached;
                return false;
            }

            context.RefreshTokens.Update(revoked);
            context.RefreshTokens.Add(replacement);
            await context.SaveChangesAsync();
            return true;
        });

    public async Task RevokeFamily(Guid familyId, DateTime revokedAt)
    {
        var familyTokens = await context.RefreshTokens
            .Where(x => x.FamilyId == familyId && x.RevokedAt == null)
            .ToListAsync();

        if (familyTokens.Count == 0) return;

        foreach (var token in familyTokens)
            token.RevokedAt = revokedAt;

        await context.SaveChangesAsync();
    }

}