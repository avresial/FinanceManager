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
            await ExpireActiveLinks(token.UserId, token.CreatedAt, cancellationToken);
            context.PasswordResetTokens.Add(token);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public async Task Discard(string tokenHash, CancellationToken cancellationToken)
    {
        if (await FindOwner(tokenHash, cancellationToken) is not int userId) return;

        await UserWriteLock.Execute(context, userId, async () =>
        {
            var token = await context.PasswordResetTokens.SingleOrDefaultAsync(
                x => x.TokenHash == tokenHash && x.UsedAt == null, cancellationToken);
            if (token is null) return false;

            context.PasswordResetTokens.Remove(token);
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public async Task<bool> TryReset(string tokenHash, string password, DateTime now, CancellationToken cancellationToken)
    {
        if (await FindOwner(tokenHash, cancellationToken) is not int userId || userId <= 0) return false;

        return await UserWriteLock.Execute(context, userId, async () =>
        {
            var resetAt = clock.UtcNow > now ? clock.UtcNow : now;
            var token = await context.PasswordResetTokens.SingleOrDefaultAsync(
                x => x.TokenHash == tokenHash && x.UsedAt == null && x.ExpiresAt > resetAt, cancellationToken);
            if (token is null) return false;

            var user = await context.Users.SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (user is null || user.Login is "guest" or "demo" or "testuser") return false;

            await EndSessions(user.Id, resetAt, cancellationToken);

            token.UsedAt = resetAt;
            user.Password = password;
            user.PasswordChangedAt = resetAt;
            user.FailedLoginAttempts = 0;
            user.LockoutEndUtc = null;

            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task<bool> TryChangePassword(int userId, string? currentPassword, string newPassword, CancellationToken cancellationToken) =>
        UserWriteLock.Execute(context, userId, async () =>
        {
            var user = await context.Users.SingleOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (user is null) return false;

            // The request may already track this user from before the lock; a reset can have finished since then.
            await context.Entry(user).ReloadAsync(cancellationToken);
            if (currentPassword is not null && !string.Equals(user.Password, currentPassword, StringComparison.Ordinal))
                return false;

            var now = clock.UtcNow;
            await EndSessions(userId, now, cancellationToken);
            await ExpireActiveLinks(userId, now, cancellationToken);
            user.Password = newPassword;
            user.PasswordChangedAt = now;

            await context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);

    public Task<bool> WasPasswordChangedSince(int userId, DateTime since, CancellationToken cancellationToken) =>
        context.Users.AnyAsync(x => x.Id == userId && x.PasswordChangedAt >= since, cancellationToken);

    private Task<int?> FindOwner(string tokenHash, CancellationToken cancellationToken) =>
        context.PasswordResetTokens.AsNoTracking().Where(x => x.TokenHash == tokenHash)
            .Select(x => (int?)x.UserId).SingleOrDefaultAsync(cancellationToken);

    private async Task ExpireActiveLinks(int userId, DateTime now, CancellationToken cancellationToken)
    {
        var active = await context.PasswordResetTokens
            .Where(x => x.UserId == userId && x.UsedAt == null && x.ExpiresAt > now).ToListAsync(cancellationToken);
        foreach (var token in active)
            token.ExpiresAt = token.CreatedAt;
    }

    private async Task EndSessions(int userId, DateTime now, CancellationToken cancellationToken)
    {
        // Guests have negative ids and can never hold an MCP grant; their sandbox does not support revoking them.
        if (userId > 0)
            await mcpGrants.RevokeSubjectAsync(userId.ToString(CultureInfo.InvariantCulture), cancellationToken);

        var sessions = await context.RefreshTokens.Where(x => x.UserId == userId && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions)
            session.RevokedAt = now;
    }
}