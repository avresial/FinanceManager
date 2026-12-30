using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Infrastructure.Features.Identity.Repositories;
using FinanceManager.Infrastructure.Persistence;
using OpenIddict.Abstractions;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FinanceManager.Infrastructure.Features.Mcp.OAuth;

public sealed class McpOAuthGrantIssuer(
    AppDbContext context,
    IPasswordResetTokenRepository passwords,
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations)
{
    /// <summary>
    /// Stores the authorization under the account's write lock. A password reset or change either finished before, and the session
    /// that approved the grant is refused, or comes after and revokes it. Returns <c>null</c> when refused.
    /// </summary>
    public async Task<string?> TryCreateAsync(ClaimsIdentity identity, int userId, string clientId,
        ImmutableArray<string> scopes, DateTime sessionIssuedAt, CancellationToken cancellationToken, Uri? redirectUri = null)
    {
        var application = await applications.FindByClientIdAsync(clientId, cancellationToken);
        if (application is null || await applications.GetIdAsync(application, cancellationToken) is not string applicationId)
            return null;

        string? authorizationId = null;
        var created = await UserWriteLock.Execute(context, userId, async () =>
        {
            if (await passwords.WasPasswordChangedSince(userId, sessionIssuedAt, cancellationToken)) return false;

            var descriptor = new OpenIddictAuthorizationDescriptor
            {
                Principal = new ClaimsPrincipal(identity),
                Subject = userId.ToString(CultureInfo.InvariantCulture),
                ApplicationId = applicationId,
                CreationDate = DateTimeOffset.UtcNow,
                Type = AuthorizationTypes.AdHoc,
                Status = Statuses.Valid
            };
            descriptor.Scopes.UnionWith(scopes);
            if (redirectUri is not null)
                descriptor.Properties[McpConnections.HostProperty] = JsonSerializer.SerializeToElement(McpConnections.CallbackHost(redirectUri));
            var authorization = await authorizations.CreateAsync(descriptor, cancellationToken);
            authorizationId = await authorizations.GetIdAsync(authorization, cancellationToken);
            return authorizationId is not null;
        }, cancellationToken);

        return created ? authorizationId : null;
    }
}