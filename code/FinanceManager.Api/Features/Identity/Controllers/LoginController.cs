using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Api.Features.Insights.Services;
using FinanceManager.Application.Commands.Login;
using FinanceManager.Application.Identity;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Administration.Monitoring;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace FinanceManager.Api.Features.Identity.Controllers;

[Route("api/[controller]")]
[ApiController]
[Tags("Authentication")]
[EnableRateLimiting(RateLimitingServiceCollectionExtension.AuthPolicy)]
public class LoginController(JwtTokenGenerator jwtTokenGenerator, IUserRepository userRepository, IActiveUsersRepository activeUsersRepository,
    IGuestLoginService guestLoginService,
    IInsightsGenerationChannel insightsGenerationChannel,
    IRefreshTokenService refreshTokenService, IAccountLockoutService accountLockoutService,
    IOptions<RefreshTokenOptions> refreshOptions,
    ILogger<LoginController> logger) : ControllerBase
{
    private const string _lockedOutMessage =
        "This account is temporarily locked due to repeated failed login attempts. Please try again later.";

    [AllowAnonymous]
    [HttpPost(Name = "Login")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(LoginResponseModel))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Login(LoginRequestModel requestModel, CancellationToken cancellationToken = default)
    {
        if (string.Equals(requestModel.UserName, GuestLoginService.GuestLogin, StringComparison.OrdinalIgnoreCase))
            return await LoginAsGuest(cancellationToken);

        // Logins are case-insensitive emails stored lowercased at registration. Normalize here so a sign-in with
        // different casing — or a direct API caller that doesn't pre-lowercase like the Blazor client does — still
        // matches the stored row and shares a single lockout key.
        var userName = requestModel.UserName.ToLowerInvariant();

        // Per-account brute-force guard: refuse a locked account before touching its password so a flood of guesses
        // against one login can't keep checking credentials even when it rotates source IPs past the per-IP limiter.
        if (await accountLockoutService.IsLockedOut(userName, cancellationToken))
        {
            logger.LogWarning("Login refused for a locked-out account.");
            return StatusCode(StatusCodes.Status403Forbidden, _lockedOutMessage);
        }

        var issuedAt = DateTime.UtcNow;
        var credentials = await userRepository.GetCredentials(userName, cancellationToken);
        if (!PasswordHash.Verify(requestModel.Password, credentials?.PasswordHash, out var needsUpgrade) ||
            credentials is not { } verified)
        {
            await accountLockoutService.RegisterFailedAttempt(userName, cancellationToken);
            return Forbid();
        }

        var user = verified.User;
        await accountLockoutService.Reset(userName, cancellationToken);

        var token = jwtTokenGenerator.GenerateToken(userName, user.UserId, user.UserRole, issuedAt: issuedAt);

        try
        {
            await activeUsersRepository.Add(token.UserId, DateOnly.FromDateTime(DateTime.UtcNow));
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Adding user {UserId} to the active-user repository cancelled or timed out.", token.UserId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error occurred while adding user to active users repository");
        }

        try
        {
            await insightsGenerationChannel.QueueUser(token.UserId, cancellationToken);
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Insights generation queueing cancelled for user {UserId}.", token.UserId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error occurred while queueing user {UserId} for insights generation", token.UserId);
        }

        // Persist the session beyond the short-lived access token by issuing a rotating refresh token. Guests are
        // deliberately excluded below — their sandboxes are throwaway and stay on a single short-lived token.
        var storedHashChanged = false;
        try
        {
            var refreshToken = await refreshTokenService.IssueForPassword(user.UserId, verified.PasswordHash, cancellationToken);
            if (refreshToken is null)
            {
                // A concurrent sign-in may have upgraded the hash after we verified it, or the password was replaced.
                // Until the typed password is checked again, an error below must fail the sign-in.
                storedHashChanged = true;
                var latest = await userRepository.GetCredentials(userName, cancellationToken);
                if (latest is not { } current || current.User.UserId != user.UserId ||
                    current.PasswordHash == verified.PasswordHash ||
                    !PasswordHash.Verify(requestModel.Password, current.PasswordHash))
                    return Forbid();

                storedHashChanged = false;
                refreshToken = await refreshTokenService.IssueForPassword(user.UserId, current.PasswordHash, cancellationToken);
                if (refreshToken is null) return Forbid();
                needsUpgrade = false;
            }
            RefreshTokenCookie.Append(Response, Request.IsHttps, refreshOptions.Value.CookieName, refreshToken,
                DateTimeOffset.UtcNow.AddDays(refreshOptions.Value.SlidingValidityDays));
        }
        catch (OperationCanceledException ex) when (!storedHashChanged)
        {
            logger.LogDebug(ex, "Refresh-token issuance cancelled for user {UserId}.", user.UserId);
        }
        catch (Exception ex) when (!storedHashChanged)
        {
            logger.LogError(ex, "Error occurred while issuing a refresh token for user {UserId}", user.UserId);
        }

        if (needsUpgrade)
        {
            try
            {
                await userRepository.TryUpgradePasswordHash(user.UserId, verified.PasswordHash,
                    PasswordHash.Create(requestModel.Password), cancellationToken);
            }
            catch (Exception)
            {
                logger.LogWarning("Could not upgrade the password hash for user {UserId}.", user.UserId);
            }
        }

        return Ok(token);
    }

    private async Task<IActionResult> LoginAsGuest(CancellationToken cancellationToken)
    {
        var token = await guestLoginService.LoginAsGuest(cancellationToken);
        return token is null ? StatusCode(StatusCodes.Status500InternalServerError) : Ok(token);
    }
}