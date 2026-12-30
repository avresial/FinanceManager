using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Api.Features.Mcp.OAuth;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using System.Security.Claims;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;

namespace FinanceManager.Api.Features.Mcp.Controllers;

[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[EnableRateLimiting(RateLimitingServiceCollectionExtension.AuthPolicy)]
public sealed class McpOAuthController(
    IOptions<McpOAuthOptions> options,
    IUserRepository users,
    IPasswordResetTokenRepository passwords,
    McpOAuthGrantIssuer grants,
    IOpenIddictApplicationManager applications,
    IAntiforgery antiforgery,
    IOptions<AntiforgeryOptions> antiforgeryOptions,
    McpOAuthConsentStore consent) : ControllerBase
{
    [AcceptVerbs("GET", "POST")]
    [Route("connect/authorize")]
    public async Task<IActionResult> Authorize(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
            return NotFound();

        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";

        var request = HttpContext.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OAuth authorization request is unavailable.");
        // Use the effective URI from OpenIddict, including the registered default when omitted.
        var validation = HttpContext.Features.Get<OpenIddictServerAspNetCoreFeature>()?.Transaction
            ?.GetProperty<ValidateAuthorizationRequestContext>(typeof(ValidateAuthorizationRequestContext).FullName!);
        if (!Uri.TryCreate(validation?.RedirectUri, UriKind.Absolute, out var redirectUri))
            return BadRequest("The authorization request has no validated redirect URI.");

        // Browsers can apply form-action to both the POST and the subsequent redirect.
        var callbackOrigin = new UriBuilder(redirectUri) { Host = redirectUri.IdnHost }.Uri
            .GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
        if (request.ResponseMode is ResponseModes.FormPost)
        {
            Response.Headers["Content-Security-Policy"] =
                $"default-src 'none'; script-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action {callbackOrigin}";
        }

        var resources = request.GetResources().ToArray();
        if (resources.Length != 1 ||
            !string.Equals(resources[0], options.Value.Resource, StringComparison.Ordinal))
        {
            return OAuthError(Errors.InvalidTarget, "The requested MCP resource is invalid.");
        }

        var scopes = request.GetScopes().ToArray();
        if (!scopes.Contains("mcp", StringComparer.Ordinal) ||
            scopes.Any(scope => scope is not "mcp" and not Scopes.OfflineAccess))
        {
            return OAuthError(Errors.InvalidScope, "The MCP scope is required and no other scopes are supported.");
        }

        var form = HttpMethods.IsPost(Request.Method)
            ? await Request.ReadFormAsync(cancellationToken)
            : null;
        var parameters = form is null
            ? Request.Query.AsEnumerable()
            : form.AsEnumerable();
        var antiforgeryField = antiforgeryOptions.Value.FormFieldName;
        var oauthParameters = parameters
            .Where(pair => !McpOAuthConsentPage.IsDecisionField(pair.Key, antiforgeryField))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToArray();
        var isDecision = oauthParameters.Length != parameters.Count();
        if (isDecision && (form is null || Request.QueryString.HasValue))
            return InvalidDecision();

        if (request.HasPromptValue(PromptValues.None))
            return OAuthError(Errors.ConsentRequired, "This request requires your consent.");

        var session = await HttpContext.AuthenticateAsync(McpOAuthAuthentication.SessionScheme);
        var sessionId = session.Principal?.FindFirstValue(McpOAuthAuthentication.SessionIdClaim);
        var subject = session.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!session.Succeeded || string.IsNullOrEmpty(sessionId) || !int.TryParse(subject, out var userId))
            return isDecision ? InvalidDecision() : RedirectToLogin(oauthParameters);

        var user = await users.GetUser(userId);
        if (user is null || SessionIssuedAt.Read(session.Principal) is not DateTime issuedAt ||
            await passwords.WasPasswordChangedSince(userId, issuedAt, cancellationToken))
        {
            await HttpContext.SignOutAsync(McpOAuthAuthentication.SessionScheme);
            return isDecision ? InvalidDecision() : RedirectToLogin(oauthParameters);
        }

        // Antiforgery uses the cookie-authenticated identity that will receive the grant.
        HttpContext.User = session.Principal!;
        if (!isDecision)
        {
            var client = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken);
            if (client is null)
                return BadRequest("The client is no longer registered.");

            var appName = await applications.GetDisplayNameAsync(client, cancellationToken);
            var nonce = consent.Create(userId, sessionId, redirectUri.OriginalString, oauthParameters);
            if (nonce is null)
                return StatusCode(StatusCodes.Status503ServiceUnavailable, "We can’t handle this connection request right now. Try again in a few minutes.");

            Response.Headers["X-Frame-Options"] = "DENY";
            var tokens = antiforgery.GetAndStoreTokens(HttpContext);
            Response.Headers["Content-Security-Policy"] =
                $"default-src 'none'; style-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self' {callbackOrigin}";
            return Content(McpOAuthConsentPage.Render(
                appName, user.Login, redirectUri, scopes.Contains(Scopes.OfflineAccess), oauthParameters, nonce, tokens),
                "text/html; charset=utf-8");
        }

        if (form is null ||
            !form.TryGetValue(McpOAuthConsentPage.DecisionField, out var decision) || decision.Count != 1 ||
            decision[0] is not ("allow" or "deny") ||
            !form.TryGetValue(McpOAuthConsentPage.NonceField, out var nonceField) || nonceField.Count != 1 ||
            !await antiforgery.IsRequestValidAsync(HttpContext) ||
            !consent.TryConsume(nonceField.ToString(), userId, sessionId, redirectUri.OriginalString, oauthParameters))
        {
            return InvalidDecision();
        }

        if (decision[0] == "deny")
            return OAuthError(Errors.AccessDenied, "The user declined the connection.");

        var identity = new ClaimsIdentity(
            TokenValidationParameters.DefaultAuthenticationType,
            Claims.Name,
            Claims.Role);
        identity.AddClaim(Claims.Subject, user.UserId.ToString());
        identity.AddClaim(Claims.Name, user.Login);
        foreach (var role in user.UserRole.GetAssignedRoles())
            identity.AddClaim(Claims.Role, role);

        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(scopes);
        principal.SetResources(resources[0]);
        principal.SetDestinations(static _ => [Destinations.AccessToken]);

        // Every token of this connection hangs on this authorization, so a later password reset or change that revokes it ends them all.
        var authorizationId = await grants.TryCreateAsync(
            identity, userId, request.ClientId!, principal.GetScopes(), issuedAt, cancellationToken, redirectUri);
        if (authorizationId is null)
        {
            await HttpContext.SignOutAsync(McpOAuthAuthentication.SessionScheme);
            return InvalidDecision();
        }

        principal.SetAuthorizationId(authorizationId);

        return SignIn(principal, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private IActionResult InvalidDecision() =>
        BadRequest("This connection request is no longer valid. Start again from the app.");

    private IActionResult RedirectToLogin(KeyValuePair<string, StringValues>[] parameters)
    {
        var returnUrl = UriHelper.BuildAbsolute(
            Request.Scheme, Request.Host, Request.PathBase, Request.Path, QueryString.Create(parameters));
        if (!McpOAuthReturnUrlValidator.IsValid(returnUrl, options.Value))
            return OAuthError(Errors.InvalidRequest, "The authorization request origin is invalid.");

        return Redirect(QueryHelpers.AddQueryString(options.Value.LoginUrl, "returnUrl", returnUrl));
    }

    private IActionResult OAuthError(string error, string description) => Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description
        }),
        OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
}