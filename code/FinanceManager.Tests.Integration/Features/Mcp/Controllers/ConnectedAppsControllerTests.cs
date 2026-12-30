using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FinanceManager.Tests.Integration.Features.Mcp.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public sealed class ConnectedAppsControllerTests
{
    [Fact]
    public async Task LegacyConnections_OnlyListLiveGrantsAndDisconnectIndividually()
    {
        var ct = TestContext.Current.CancellationToken;
        using var app = new FinanceManagerApiTestApp();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync(ct);
        await services.GetRequiredService<McpOAuthConfigurationReconciler>()
            .ReconcileAsync(services.GetRequiredService<IOptions<McpOAuthOptions>>().Value, ct);
        var clients = services.GetRequiredService<IOpenIddictApplicationManager>();
        var client = await clients.FindByClientIdAsync("finance-manager-mcp-test", ct);
        var applicationId = await clients.GetIdAsync(client!, ct);
        var authorizations = services.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
        foreach (var minutes in new[] { -10, 10, 20 })
        {
            var grant = await authorizations.CreateAsync(new ClaimsIdentity(), "9452", applicationId!,
                AuthorizationTypes.AdHoc, ["mcp"], ct);
            await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = applicationId,
                AuthorizationId = await authorizations.GetIdAsync(grant, ct),
                Type = TokenTypeIdentifiers.AccessToken,
                Status = Statuses.Valid,
                Subject = "9452",
                CreationDate = DateTimeOffset.UtcNow.AddHours(-1),
                ExpirationDate = DateTimeOffset.UtcNow.AddMinutes(minutes)
            }, ct);
        }

        app.Client.DefaultRequestHeaders.Authorization = new("Bearer", services.GetRequiredService<JwtTokenGenerator>()
            .GenerateToken("legacy", 9452, UserRole.User, false).AccessToken);
        const string path = "/api/connected-apps";
        var listed = (await app.Client.GetFromJsonAsync<ConnectedApp[]>(path, ct))!;
        Assert.Equal(2, listed.Length);
        Assert.All(listed, connection => Assert.Null(connection.CallbackHost));
        Assert.Equal(HttpStatusCode.NoContent, (await app.Client.DeleteAsync($"{path}/{listed[0].Id}", ct)).StatusCode);
        Assert.Equal(listed[1], Assert.Single((await app.Client.GetFromJsonAsync<ConnectedApp[]>(path, ct))!));
    }
}