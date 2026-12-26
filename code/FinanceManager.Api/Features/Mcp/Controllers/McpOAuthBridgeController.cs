using FinanceManager.Api.Features.Mcp.OAuth;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace FinanceManager.Api.Features.Mcp.Controllers;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("api/Auth/oauth-bridge")]
[EnableRateLimiting(RateLimitingServiceCollectionExtension.AuthPolicy)]
public sealed class McpOAuthBridgeController(
    IOptions<McpOAuthOptions> options,
    McpOAuthBridgeTokenValidator tokenValidator,
    IUserRepository users,
    IPasswordResetTokenRepository passwordResets,
    IAntiforgery antiforgery,
    ILogger<McpOAuthBridgeController> logger) : ControllerBase
{
    [HttpPost]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> Bridge([FromForm] McpOAuthBridgeRequest request, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
            return NotFound();
        if (!await ValidateAntiforgeryToken())
            return Forbid();
        if (!McpOAuthReturnUrlValidator.IsValid(request.ReturnUrl, options.Value))
            return BadRequest(new { message = "The return URL is invalid." });

        var principal = tokenValidator.Validate(request.Token);
        if (principal is null)
            return Unauthorized();
        if (string.Equals(principal.FindFirstValue(GuestClaims.IsGuest), "true", StringComparison.OrdinalIgnoreCase))
            return StatusCode(StatusCodes.Status403Forbidden);
        if (!int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ||
            await users.GetUser(userId) is null ||
            !long.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Iat), out var issuedAt) ||
            await passwordResets.WasResetSince(userId, DateTimeOffset.FromUnixTimeSeconds(issuedAt).UtcDateTime, cancellationToken))
        {
            return Unauthorized();
        }

        var sessionIdentity = new ClaimsIdentity(McpOAuthAuthentication.SessionScheme);
        sessionIdentity.AddClaim(new Claim(ClaimTypes.NameIdentifier, userId.ToString()));
        sessionIdentity.AddClaim(new Claim(McpOAuthAuthentication.SessionIdClaim, Guid.NewGuid().ToString("N")));
        await HttpContext.SignInAsync(
            McpOAuthAuthentication.SessionScheme,
            new ClaimsPrincipal(sessionIdentity),
            new AuthenticationProperties
            {
                IsPersistent = false,
                IssuedUtc = DateTimeOffset.FromUnixTimeSeconds(issuedAt),
                ExpiresUtc = DateTimeOffset.UtcNow.Add(options.Value.AuthorizationSessionLifetime)
            });

        return Redirect(request.ReturnUrl!);
    }

    private async Task<bool> ValidateAntiforgeryToken()
    {
        try
        {
            await antiforgery.ValidateRequestAsync(HttpContext);
            return true;
        }
        catch (AntiforgeryValidationException ex)
        {
            logger.LogWarning(ex, "Rejected MCP OAuth bridge request with an invalid antiforgery token.");
            return false;
        }
    }
}

public sealed record McpOAuthBridgeRequest(string? Token, string? ReturnUrl);