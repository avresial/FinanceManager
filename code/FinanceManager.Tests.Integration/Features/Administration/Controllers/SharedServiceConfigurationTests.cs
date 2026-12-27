using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Domain.Administration;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Administration.Controllers;

[Trait("Category", "Integration")]
public class SharedServiceConfigurationTests(OptionsProvider optionsProvider) : IClassFixture<OptionsProvider>
{
    private const string _storedKey = "stored-key";
    private readonly JwtTokenGenerator _tokens = new(new OptionsWrapper<JwtAuthOptions>(optionsProvider.Get<JwtAuthOptions>("JwtConfig")));

    [Fact]
    public async Task SwitchedOffService_AfterGuestRequest_StaysOffForOtherUsers()
    {
        var ct = TestContext.Current.CancellationToken;
        var providers = new RecordingHandler();
        await using var app = await CreateAppAsync(providers);
        await SearchAsGuestAsync(app, "FIRST", ct);
        providers.Hosts.Clear();

        Authorize(app, _tokens.GenerateToken("user", 1, UserRole.User).AccessToken);
        (await app.Client.GetAsync("api/investments/instruments/search?query=SECOND", ct)).EnsureSuccessStatusCode();

        Assert.DoesNotContain("api.openfigi.com", providers.Hosts);
    }

    [Fact]
    public async Task SaveWithoutKey_AfterGuestRequest_KeepsStoredKey()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await CreateAppAsync(new RecordingHandler());
        await SearchAsGuestAsync(app, "FIRST", ct);

        Authorize(app, _tokens.GenerateToken("admin", 1, UserRole.Admin).AccessToken);
        var response = await app.Client.PutAsJsonAsync("api/admin/service-keys/OpenFigi",
            new UpdateServiceKeyRequest("https://api.openfigi.com/v3", null, false), ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var scope = app.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .ExternalServiceConfigurations.FindAsync(["OpenFigi"], ct);
        Assert.Equal(_storedKey, stored?.ApiKey);
    }

    private static async Task<FinanceManagerApiTestApp> CreateAppAsync(RecordingHandler providers)
    {
        var app = new FinanceManagerApiTestApp(services => services.ConfigureHttpClientDefaults(
            builder => builder.ConfigurePrimaryHttpMessageHandler(() => providers)));

        using var scope = app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.ExternalServiceConfigurations.Add(new ExternalServiceConfiguration
        {
            ServiceName = "OpenFigi",
            BaseUrl = "https://api.openfigi.com/v3",
            ApiKey = _storedKey,
            IsEnabled = false,
        });
        await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        return app;
    }

    // The first request after start fills the shared configuration cache.
    private async Task SearchAsGuestAsync(FinanceManagerApiTestApp app, string query, CancellationToken ct)
    {
        var sessions = app.Services.GetRequiredService<IGuestSessionStore>();
        var guestId = sessions.TryReserve().GuestUserId!.Value;
        sessions.Activate(guestId);
        Authorize(app, _tokens.GenerateToken("guest", guestId, UserRole.User, isGuest: true).AccessToken);
        (await app.Client.GetAsync($"api/investments/instruments/search?query={query}", ct)).EnsureSuccessStatusCode();
    }

    private static void Authorize(FinanceManagerApiTestApp app, string token) =>
        app.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    // Stands in for every external provider, so the test never leaves the machine.
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public ConcurrentBag<string> Hosts { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Hosts.Add(request.RequestUri?.Host ?? string.Empty);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        }
    }
}