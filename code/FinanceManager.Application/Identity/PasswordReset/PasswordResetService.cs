using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Identity.Validation;
using FinanceManager.Domain.Shared.Services;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;

namespace FinanceManager.Application.Identity.PasswordReset;

public class PasswordResetService(
    IUserRepository userRepository,
    IPasswordResetTokenRepository tokenRepository,
    IOptions<PasswordResetOptions> options,
    IDateTimeProvider dateTimeProvider) : IPasswordResetService
{
    public async Task<string?> RequestReset(string login, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.GetUser(login);
        if (user is null || user.UserId <= 0 || user.Login is "guest" or "demo" or "testuser" ||
            !string.Equals(user.Login.ToLowerInvariant(), login, StringComparison.Ordinal))
            return null;

        var now = dateTimeProvider.UtcNow;
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var token = new PasswordResetToken
        {
            UserId = user.UserId,
            TokenHash = Hash(rawToken),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(options.Value.TokenValidityMinutes),
        };
        var issued = await tokenRepository.TryIssue(token, now.AddMinutes(-options.Value.RequestWindowMinutes),
            options.Value.AccountRequestLimit, cancellationToken);
        return issued ? rawToken : null;
    }

    public Task DiscardReset(string rawToken, CancellationToken cancellationToken = default) =>
        tokenRepository.Discard(Hash(rawToken), cancellationToken);

    public Task<bool> ResetPassword(string rawToken, string newPassword, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || !NewPasswordRule.IsMet(newPassword))
            return Task.FromResult(false);

        return tokenRepository.TryReset(Hash(rawToken), PasswordEncryptionProvider.EncryptPassword(newPassword),
            dateTimeProvider.UtcNow, cancellationToken);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}