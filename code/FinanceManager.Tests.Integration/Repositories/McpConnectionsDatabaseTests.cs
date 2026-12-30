using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using System.Security.Claims;
using System.Text.Json;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class McpConnectionsDatabaseTests
{
    private const int _ownerId = 7;

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task ListAndDisconnect_WorkOnARelationalDatabase(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), $"Docker is required for the {provider} connected apps test.");
        var connection = provider == "PostgreSql"
            ? await SharedDatabaseServers.NewPostgresDatabase(ct)
            : await SharedDatabaseServers.NewSqlServerDatabase(ct);
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options =>
        {
            if (provider == "PostgreSql") options.UseNpgsql(connection);
            else options.UseSqlServer(connection);
            options.UseOpenIddict();
        });
        services.AddOpenIddict().AddCore(core => core.UseEntityFrameworkCore().UseDbContext<AppDbContext>());
        services.AddScoped<McpConnections>();
        await using var root = services.BuildServiceProvider();

        await using (var scope = root.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync(ct);
            var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var application = await applications.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = "sample",
                DisplayName = "Sample app",
                ClientType = ClientTypes.Public
            }, ct);
            var applicationId = (await applications.GetIdAsync(application, ct))!;
            await AddGrant(scope.ServiceProvider, applicationId, _ownerId, "app.example", TimeSpan.FromMinutes(10), ct);
            await AddGrant(scope.ServiceProvider, applicationId, _ownerId, "expired.example", TimeSpan.FromMinutes(-10), ct);
            await AddGrant(scope.ServiceProvider, applicationId, _ownerId + 1, "other.example", TimeSpan.FromMinutes(10), ct);
        }

        await using var request = root.CreateAsyncScope();
        var connections = request.ServiceProvider.GetRequiredService<McpConnections>();
        var app = Assert.Single(await connections.ListAsync(_ownerId, ct));
        Assert.Equal("Sample app", app.Name);
        Assert.Equal("app.example", app.CallbackHost);
        Assert.NotNull(app.ConnectedOn);
        Assert.Equal(TimeSpan.Zero, Assert.NotNull(app.LastUsed).Offset);

        Assert.False(await connections.DisconnectAsync(_ownerId + 1, app.Id, ct));
        Assert.True(await connections.DisconnectAsync(_ownerId, app.Id, ct));
        Assert.Empty(await connections.ListAsync(_ownerId, ct));
        Assert.Single(await connections.ListAsync(_ownerId + 1, ct));
    }

    // One refresh token already used, and its replacement that ends after the given time.
    private static async Task AddGrant(IServiceProvider services, string applicationId, int ownerId, string host, TimeSpan endsIn, CancellationToken ct)
    {
        var authorizations = services.GetRequiredService<IOpenIddictAuthorizationManager>();
        var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
        var descriptor = new OpenIddictAuthorizationDescriptor
        {
            ApplicationId = applicationId,
            CreationDate = DateTimeOffset.UtcNow.AddHours(-1),
            Principal = new ClaimsPrincipal(new ClaimsIdentity()),
            Status = Statuses.Valid,
            Subject = ownerId.ToString(),
            Type = AuthorizationTypes.AdHoc
        };
        descriptor.Properties[McpConnections.HostProperty] = JsonSerializer.SerializeToElement(host);
        var grantId = await authorizations.GetIdAsync(await authorizations.CreateAsync(descriptor, ct), ct);

        foreach (var used in new[] { true, false })
        {
            var token = await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = applicationId,
                AuthorizationId = grantId,
                CreationDate = DateTimeOffset.UtcNow.AddHours(-1),
                ExpirationDate = DateTimeOffset.UtcNow + endsIn,
                Status = Statuses.Valid,
                Subject = ownerId.ToString(),
                Type = TokenTypeIdentifiers.RefreshToken
            }, ct);
            if (used) Assert.True(await tokens.TryRedeemAsync(token, ct));
        }
    }
}