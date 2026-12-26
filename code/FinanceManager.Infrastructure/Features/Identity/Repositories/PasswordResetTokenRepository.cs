using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace FinanceManager.Infrastructure.Features.Identity.Repositories;

public class PasswordResetTokenRepository(AppDbContext context, McpOAuthGrantRevoker mcpGrants, IDateTimeProvider clock) : IPasswordResetTokenRepository
{
    public Task<bool> TryIssue(PasswordResetToken token, DateTime windowStart, int accountLimit, CancellationToken cancellationToken) =>
        UserWriteLock.Execute(context, token.UserId, async () =>
        {
            var tokens = context.PasswordResetTokens.Where(x => x.UserId == token.UserId);
            if (await tokens.CountAsync(x => x.CreatedAt > windowStart, cancellationToken) >= accountLimit)
                return false;

            // Expiring a superseded link keeps the issuance history intact and reserves UsedAt for actual resets.
            var active = await tokens.Where(x => x.UsedAt == null && x.ExpiresAt > token.CreatedAt)
                .ToListAsync(cancellationToken);
            foreach (var previous in active)
                previous.ExpiresAt = previous.CreatedAt;

            context.PasswordResetTokens.Add(token);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public async Task<bool> TryReset(string tokenHash, string password, DateTime now, CancellationToken cancellationToken)
    {
        var userId = await context.PasswordResetTokens.AsNoTracking().Where(x => x.TokenHash == tokenHash)
            .Select(x => (int?)x.UserId).SingleOrDefaultAsync(cancellationToken);
        if (userId is not > 0) return false;

        return await UserWriteLock.Execute(context, userId.Value, async () =>
        {
            var resetAt = clock.UtcNow > now ? clock.UtcNow : now;
            var token = await context.PasswordResetTokens.SingleOrDefaultAsync(
                x => x.TokenHash == tokenHash && x.UsedAt == null && x.ExpiresAt > resetAt, cancellationToken);
            if (token is null) return false;

            var user = await context.Users.SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (user is null || user.Login is "guest" or "demo" or "testuser") return false;

            await mcpGrants.RevokeSubjectAsync(user.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
            var sessions = await context.RefreshTokens.Where(x => x.UserId == user.Id && x.RevokedAt == null)
                .ToListAsync(cancellationToken);

            token.UsedAt = resetAt;
            user.Password = password;
            user.FailedLoginAttempts = 0;
            user.LockoutEndUtc = null;
            foreach (var session in sessions)
                session.RevokedAt = resetAt;

            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task<bool> WasResetSince(int userId, DateTime since, CancellationToken cancellationToken) =>
        context.PasswordResetTokens.AnyAsync(x => x.UserId == userId && x.UsedAt >= since, cancellationToken);
}