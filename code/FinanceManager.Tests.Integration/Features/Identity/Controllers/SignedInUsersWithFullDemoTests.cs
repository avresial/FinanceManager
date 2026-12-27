using FinanceManager.Api.Features.Identity.Controllers;
using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Commands.Login;
using FinanceManager.Application.Identity;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Import;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Moq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Xunit;
using static FinanceManager.Tests.Integration.Features.Mcp.McpOAuthConsentTestForm;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

/// <summary>Everything a registered user does keeps working while the demo is full, and never reaches the demo's sessions.</summary>
[Collection("api")]
[Trait("Category", "Integration")]
public sealed class SignedInUsersWithFullDemoTests : IDisposable
{
    private const int _userId = 6321;
    private const string _login = "full-demo-user@example.test";
    private const string _password = "registered-password";
    private const string _redirectUri = "http://127.0.0.1:6274/oauth/no-pkce-callback";
    private static readonly string _authorizationUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
    {
        ["client_id"] = "finance-manager-mcp-test-no-pkce",
        ["response_type"] = "code",
        ["redirect_uri"] = _redirectUri,
        ["scope"] = "mcp offline_access",
        ["resource"] = "http://localhost/mcp",
        ["state"] = "test-state"
    });

    // Strict: anything but asking for a place and sweeping expired ones fails the request that did it.
    private readonly Mock<IGuestSessionStore> _fullDemo = new(MockBehavior.Strict);
    private readonly FinanceManagerApiTestApp _app;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Not a primary constructor: the service overrides use this instance's mock, which a field initializer cannot.
    public SignedInUsersWithFullDemoTests()
    {
        _fullDemo.Setup(x => x.TryReserve(It.IsAny<string?>())).Returns(new GuestReservation(null, GuestRefusalReason.Full, TimeSpan.FromMinutes(1)));
        _fullDemo.Setup(x => x.GetExpired()).Returns([]);
        _app = new(services =>
        {
            services.RemoveAll<IGuestSessionStore>();
            services.AddSingleton(_fullDemo.Object);
            services.RemoveAll<IInvestmentInstrumentDiscoveryService>();
            services.AddSingleton(Mock.Of<IInvestmentInstrumentDiscoveryService>(x =>
                x.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()) ==
                Task.FromResult<IReadOnlyList<InstrumentDiscoveryResultDto>>(Array.Empty<InstrumentDiscoveryResultDto>())));
        });
    }

    [Fact]
    public async Task SignInRefreshHubsImportsAndMcp_WorkWithoutTouchingDemoSessions()
    {
        await SeedAdministrator();
        using var browser = _app.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://localhost/")
        });

        using var visitor = await browser.PostAsJsonAsync("api/Login", new LoginRequestModel("guest", "anything"), Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, visitor.StatusCode);

        // Sign-in, token check and refresh.
        await AccessToken(await browser.PostAsJsonAsync("api/Login", new LoginRequestModel(_login, _password), Ct));
        using var refresh = new HttpRequestMessage(HttpMethod.Post, "api/Auth/refresh");
        refresh.Headers.Add("X-CSRF-Token", await CsrfToken(browser));
        var token = await AccessToken(await browser.SendAsync(refresh, Ct));
        browser.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var currencies = await browser.GetAsync("api/Currency/GetAll", Ct);
        Assert.Equal(HttpStatusCode.OK, currencies.StatusCode);

        // Both imports, run to the end by their background workers.
        var cashJob = await ImportCash(browser);
        await ImportInvestments(browser);

        // Every hub, and a real connection that joins the import job.
        foreach (var hub in new[] { "currency-import", "label-setter-progress", "admin-logs" })
        {
            using var negotiate = await browser.PostAsync($"hubs/{hub}/negotiate?negotiateVersion=1", null, Ct);
            Assert.Equal(HttpStatusCode.OK, negotiate.StatusCode);
        }
        await JoinImportJob(token, cashJob);

        await UseMcp(browser, token);

        Assert.All(_fullDemo.Invocations, x => Assert.Contains(x.Method.Name,
            new[] { nameof(IGuestSessionStore.TryReserve), nameof(IGuestSessionStore.GetExpired) }));
    }

    public void Dispose() => _app.Dispose();

    private async Task SeedAdministrator()
    {
        using var scope = _app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.Database.EnsureCreatedAsync(Ct);
        database.Users.Add(new UserDto
        {
            Id = _userId,
            Login = _login,
            Password = PasswordHash.Create(_password),
            UserRole = UserRole.Admin,
            PricingLevel = PricingLevel.Basic,
            CreationDate = DateTime.UtcNow
        });
        await database.SaveChangesAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<McpOAuthConfigurationReconciler>()
            .ReconcileAsync(scope.ServiceProvider.GetRequiredService<IOptions<McpOAuthOptions>>().Value, Ct);
    }

    private static async Task<Guid> ImportCash(HttpClient browser)
    {
        using var started = await browser.PostAsJsonAsync("api/transactions/cash/import?currencyId=1",
            new[] { new CurrencyEntryImportRecordDto(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), -10m) }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var jobId = (await started.Content.ReadFromJsonAsync<CurrencyImportJobStartResponseDto>(Ct))!.JobId;

        var job = await Completed<CurrencyImportJobStatusDto>(browser, $"api/transactions/cash/import/jobs/{jobId}", x => x.Status is AsyncImportJobState.Completed or AsyncImportJobState.Failed);
        Assert.Equal((AsyncImportJobState.Completed, 1, 0), (job.Status, job.Imported, job.Failed));
        return jobId;
    }

    private static async Task ImportInvestments(HttpClient browser)
    {
        var row = new InvestmentTradeImportRow(2, new DateOnly(2026, 2, 1), "UNKNOWN", InvestmentTransactionTypeDto.Buy,
            1m, 100m, "USD", "XNAS");
        using var started = await browser.PostAsJsonAsync("api/transactions/investment/import", new[] { row }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);

        var job = await Completed<InvestmentImportJobStatus>(browser, started.Headers.Location!.ToString(), x => x.IsComplete);
        // The unknown instrument is the only complaint: the row was processed, not refused.
        Assert.Contains("CSV row 2 (UNKNOWN)", Assert.Single(job.Errors));
    }

    private static async Task<T> Completed<T>(HttpClient browser, string route, Func<T, bool> isComplete)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            var status = await browser.GetFromJsonAsync<T>(route, deadline.Token);
            if (isComplete(status!)) return status!;
            await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
        }
    }

    private async Task JoinImportJob(string token, Guid jobId)
    {
        using var socket = await _app.Server.CreateWebSocketClient().ConnectAsync(
            new Uri($"ws://localhost/hubs/currency-import?access_token={Uri.EscapeDataString(token)}"), Ct);

        Assert.Equal("{}\u001e", await Exchange(socket, """{"protocol":"json","version":1}"""));
        var reply = await Exchange(socket, $$"""{"type":1,"invocationId":"1","target":"JoinJob","arguments":["{{jobId}}"]}""");

        // A completion without an error.
        Assert.Contains("\"type\":3", reply);
        Assert.DoesNotContain("\"error\"", reply);
    }

    private static async Task<string> Exchange(WebSocket socket, string message)
    {
        await socket.SendAsync(Encoding.UTF8.GetBytes(message + "\u001e"), WebSocketMessageType.Text, true, Ct);
        var buffer = new byte[4096];
        string reply;
        do
        {
            var received = await socket.ReceiveAsync(buffer, Ct);
            reply = Encoding.UTF8.GetString(buffer, 0, received.Count);
        }
        // A keep-alive ping can arrive first on a slow machine.
        while (reply == "{\"type\":6}\u001e");
        return reply;
    }

    private static async Task UseMcp(HttpClient browser, string token)
    {
        // The browser now navigates, without the bearer header the app's own calls carry.
        browser.DefaultRequestHeaders.Authorization = null;
        using var bridge = await browser.PostAsync("api/Auth/oauth-bridge", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = token,
            ["returnUrl"] = "http://localhost" + _authorizationUrl,
            ["__RequestVerificationToken"] = await CsrfToken(browser)
        }), Ct);
        Assert.Equal(HttpStatusCode.Redirect, bridge.StatusCode);

        var allowed = await SubmitDecision(browser, await ReadConsentForm(browser, _authorizationUrl, Ct), "allow", Ct);
        using var exchange = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = "finance-manager-mcp-test-no-pkce",
            ["code"] = QueryHelpers.ParseQuery(allowed.Headers.Location!.Query)["code"].ToString(),
            ["redirect_uri"] = _redirectUri
        }), Ct);
        exchange.EnsureSuccessStatusCode();
        var tokens = await exchange.Content.ReadFromJsonAsync<JsonElement>(Ct);

        using var listTools = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { } })
        };
        listTools.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        listTools.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        listTools.Headers.Authorization = new("Bearer", tokens.GetProperty("access_token").GetString());
        using var listed = await browser.SendAsync(listTools, Ct);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Contains("who_am_i", await listed.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<string> AccessToken(HttpResponseMessage response)
    {
        using (response)
        {
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<LoginResponseModel>(Ct))!.AccessToken!;
        }
    }

    private static async Task<string> CsrfToken(HttpClient browser)
    {
        using var response = await browser.GetAsync("api/Auth/csrf-token", Ct);
        var cookie = response.Headers.GetValues("Set-Cookie")
            .Single(x => x.StartsWith($"{AuthController.CsrfTokenCookieName}=", StringComparison.Ordinal));
        return WebUtility.UrlDecode(cookie.Split(';')[0].Split('=', 2)[1]);
    }
}