using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Application.Commands.Login;
using FinanceManager.Application.Identity.Seeders;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public sealed class GuestSessionLifetimeTests : IDisposable
{
    private readonly ShiftableClock _clock = new();
    private readonly FinanceManagerApiTestApp _app;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Not a primary constructor: the service overrides use this instance's clock, which a field initializer cannot.
    public GuestSessionLifetimeTests() => _app = new(services =>
    {
        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(_clock);
        services.Configure<GuestSessionOptions>(x => x.MaxActiveSessions = 1);
    });

    public void Dispose() => _app.Dispose();

    private Task<HttpResponseMessage> Visit() =>
        _app.Client.PostAsJsonAsync("api/Login", new LoginRequestModel("guest", "anything"), Ct);

    private async Task<string> Admitted()
    {
        using var response = await Visit();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<LoginResponseModel>(Ct))!.AccessToken!;
    }

    private async Task<HttpStatusCode> Use(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/Currency/GetAll");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _app.Client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task CancellationAtTheEndOfSeeding_DoesNotActivateTheSession()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var app = new FinanceManagerApiTestApp(services =>
        {
            services.Configure<GuestSessionOptions>(x => x.MaxActiveSessions = 1);
            // Dispose the scoped logger after the real seeder returns, before login issues the token.
            services.AddScoped<ILogger<GuestAccountSeeder>>(_ =>
            {
                var logger = new Mock<ILogger<GuestAccountSeeder>>();
                logger.As<IDisposable>().Setup(x => x.Dispose()).Callback(() => cancellation.Cancel());
                return logger.Object;
            });
        });
        using var scope = app.Services.CreateScope();
        var login = scope.ServiceProvider.GetRequiredService<IGuestLoginService>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => login.LoginAsGuest(cancellation.Token));

        var sessions = scope.ServiceProvider.GetRequiredService<IGuestSessionStore>();
        Assert.NotNull(sessions.TryReserve().GuestUserId);
    }

    [Fact]
    public async Task APlaceIsFreedForTheNextVisitor_OnceNoRequestOrConnectionUsesIt()
    {
        var first = await Admitted();
        Assert.Equal(HttpStatusCode.OK, await Use(first));
        using var socket = await _app.Server.CreateWebSocketClient().ConnectAsync(
            new Uri($"ws://localhost/hubs/currency-import?access_token={Uri.EscapeDataString(first)}"), Ct);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"), WebSocketMessageType.Text, true, Ct);
        await socket.ReceiveAsync(new byte[256], Ct);
        _clock.Ahead = TimeSpan.FromDays(1);

        // Expired, but the open connection still holds the session, so its database is not dropped under it.
        using (var refused = await Visit())
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.Equal(GuestSessionStore.BusyRetryAfter, refused.Headers.RetryAfter!.Delta);
        }

        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, Ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        HttpResponseMessage next;
        while ((next = await Visit()).StatusCode != HttpStatusCode.OK)
        {
            next.Dispose();
            await Task.Delay(20, deadline.Token);
        }

        using (next)
        {
            var second = (await next.Content.ReadFromJsonAsync<LoginResponseModel>(Ct))!.AccessToken!;
            Assert.Equal(HttpStatusCode.OK, await Use(second));
        }

        // The signature still holds, but the session behind the first token is gone.
        Assert.Equal(HttpStatusCode.Unauthorized, await Use(first));
    }

    [Fact]
    public async Task ARefusedVisitorWhoKeepsTrying_IsThenToldToSlowDown_WithoutUsingUpThePlace()
    {
        using var app = new FinanceManagerApiTestApp(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(_clock);
            services.Configure<GuestSessionOptions>(x => x.MaxActiveSessions = 1);
            services.PostConfigure<RateLimitingOptions>(x =>
            {
                x.Enabled = true;
                x.Auth = new RateLimitPolicyOptions { PermitLimit = 3, WindowSeconds = 600 };
            });
        });
        // The limiter counts per address, and its window is far longer than this test.
        using var visitor = From(app, IPAddress.Parse("192.0.2.1"));
        using var elsewhere = From(app, IPAddress.Parse("192.0.2.2"));
        static Task<HttpResponseMessage> Try(HttpClient client) =>
            client.PostAsJsonAsync("api/Login", new LoginRequestModel("guest", "anything"), Ct);

        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var response = await Try(visitor);
            statuses.Add(response.StatusCode);
            if (response.StatusCode != HttpStatusCode.OK)
                Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.TooManyRequests], statuses);

        // Once a place is free, the refusals and the limit reached by one address have not kept it from anyone else.
        _clock.Ahead = TimeSpan.FromDays(1);
        using var admitted = await Try(elsewhere);
        Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        using var stillLimited = await Try(visitor);
        Assert.Equal(HttpStatusCode.TooManyRequests, stillLimited.StatusCode);
    }

    private static HttpClient From(FinanceManagerApiTestApp app, IPAddress address) =>
        new(app.Server.CreateHandler(context => context.Connection.RemoteIpAddress = address))
        {
            BaseAddress = new Uri("http://localhost/")
        };
}