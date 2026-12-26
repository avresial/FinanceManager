using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Commands.Login;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace FinanceManager.Api.Features.Identity.Controllers;

[Route("api/[controller]")]
[ApiController]
[Tags("Authentication")]
public class AuthController(
    IRefreshTokenService refreshTokenService,
    JwtTokenGenerator jwtTokenGenerator,
    IUserRepository userRepository,
    IOptions<RefreshTokenOptions> refreshOptions,
    IAntiforgery antiforgery,
    ILogger<AuthController> logger) : ControllerBase
{
    public const string CsrfTokenCookieName = "fm_csrf";

    private RefreshTokenOptions Options => refreshOptions.Value;

    /// <summary>Issues an antiforgery request token that the Blazor client echoes in the X-CSRF-Token header.</summary>
    /// <remarks>
    /// Deliberately left on the lenient global limiter rather than the strict <see cref="RateLimitingServiceCollectionExtension.AuthPolicy"/>
    /// that guards the sibling actions. The client fetches a token once and reuses it for subsequent refresh/logout
    /// calls, but whenever no token is cached (first use, or after a sign-in/out clears it) the next auth operation
    /// must fetch one first; pinning that fetch to the auth budget would make such operations cost two permits and
    /// halve the effective budget. This is an idempotent read that cannot be used to brute-force credentials, so the
    /// global limiter is sufficient.
    /// </remarks>
    [AllowAnonymous]
    [HttpGet("csrf-token")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public IActionResult GetCsrfToken()
    {
        IgnoreBearer();
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        Response.Cookies.Append(CsrfTokenCookieName, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            IsEssential = true,
        });

        return NoContent();
    }

    /// <summary>
    /// Exchanges the refresh-token cookie for a fresh access token, rotating the refresh token in the process.
    /// Returns 401 (and clears the cookie) whenever the refresh token is missing, expired, or revoked.
    /// </summary>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingServiceCollectionExtension.AuthPolicy)]
    [HttpPost("refresh")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(LoginResponseModel))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(CancellationToken cancellationToken = default)
    {
        if (!await ValidateAntiforgeryToken())
            return Forbid();

        if (!Request.Cookies.TryGetValue(Options.CookieName, out var rawToken) || string.IsNullOrWhiteSpace(rawToken))
            return Unauthorized();

        var issuedAt = DateTime.UtcNow;
        var rotation = await refreshTokenService.ValidateAndRotate(rawToken, cancellationToken);
        if (rotation is not RefreshTokenRotationResult.Rotated(var userId, var newRefreshToken))
        {
            if (rotation is RefreshTokenRotationResult.Revoked)
                logger.LogWarning("A revoked refresh token was replayed; the token family has been revoked.");

            ClearCookie();
            return Unauthorized();
        }

        var user = await userRepository.GetUser(userId);
        if (user is null)
        {
            ClearCookie();
            return Unauthorized();
        }

        var token = jwtTokenGenerator.GenerateToken(user.Login, user.UserId, user.UserRole, issuedAt: issuedAt);
        AppendCookie(newRefreshToken);
        return Ok(token);
    }

    /// <summary>Revokes the current refresh token server-side and clears the cookie.</summary>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingServiceCollectionExtension.AuthPolicy)]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken = default)
    {
        if (!await ValidateAntiforgeryToken())
            return Forbid();

        if (Request.Cookies.TryGetValue(Options.CookieName, out var rawToken) && !string.IsNullOrWhiteSpace(rawToken))
            await refreshTokenService.Revoke(rawToken, cancellationToken);

        ClearCookie();
        return Ok();
    }

    private void AppendCookie(string rawToken) =>
        RefreshTokenCookie.Append(Response, Request.IsHttps, Options.CookieName, rawToken,
            DateTimeOffset.UtcNow.AddDays(Options.SlidingValidityDays));

    private void ClearCookie() =>
        RefreshTokenCookie.Delete(Response, Request.IsHttps, Options.CookieName);

    // Refresh and logout authenticate by cookie, yet the browser also sends its access token while it has one. The
    // antiforgery token is tied to the caller's identity, so it would stop matching whenever that token starts or
    // stops being valid. Tying it to nobody keeps an early refresh, or a sign-out after a page reload, from failing.
    private void IgnoreBearer() => HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());

    private async Task<bool> ValidateAntiforgeryToken()
    {
        IgnoreBearer();
        try
        {
            await antiforgery.ValidateRequestAsync(HttpContext);
            return true;
        }
        catch (AntiforgeryValidationException ex)
        {
            logger.LogWarning(ex, "Rejected auth request with an invalid antiforgery token.");
            return false;
        }
    }
}