using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Commands.Login;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.Extensions.DependencyInjection;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public class GuestSessionCapacityTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    // The host's own database registration stays: simultaneous seeds need a context per scope.
    protected override void ConfigureServices(IServiceCollection services)
    {
        services.Configure<GuestSessionOptions>(x => x.MaxActiveSessions = 2);
        // The one setting that says how long both the guest token and its place last.
        services.Configure<JwtAuthOptions>(x => x.TokenValidityMins = 30);
    }

    private Task<HttpResponseMessage> SignInAsGuest() =>
        Client.PostAsJsonAsync("api/Login", new LoginRequestModel("guest", "anything"), TestContext.Current.CancellationToken);

    [Fact]
    public async Task SimultaneousDemoSignIns_AdmitOnlyTheLimitAndTellTheRestWhenToRetry()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SignInAsGuest()));

        Assert.Equal(2, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(x => x.StatusCode != HttpStatusCode.OK), x =>
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, x.StatusCode);
            Assert.InRange(x.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromMinutes(34), TimeSpan.FromMinutes(35));
        });

        // The admitted sessions keep working while others are refused.
        var admitted = await responses.First(x => x.StatusCode == HttpStatusCode.OK)
            .Content.ReadFromJsonAsync<LoginResponseModel>(TestContext.Current.CancellationToken);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(admitted!.AccessToken);
        Assert.Equal(TimeSpan.FromMinutes(30), token.ValidTo - token.IssuedAt);
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admitted!.AccessToken);
        var currencies = await Client.GetAsync("api/Currency/GetAll", TestContext.Current.CancellationToken);
        Client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.OK, currencies.StatusCode);
    }

    [Fact]
    public async Task GuestCapacity_UsesTheClientAddressFromTheTrustedForwardedHeader()
    {
        using var app = new FinanceManagerApiTestApp(services =>
            services.Configure<GuestSessionOptions>(x =>
            {
                x.MaxActiveSessions = 10;
                x.MaxSessionsPerClientAddress = 1;
            }));
        using var client = new HttpClient(app.Server.CreateHandler(context =>
            context.Connection.RemoteIpAddress = IPAddress.Loopback))
        {
            BaseAddress = new Uri("http://localhost/")
        };

        async Task<HttpStatusCode> SignInFrom(string address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/Login")
            {
                Content = JsonContent.Create(new LoginRequestModel("guest", "anything"))
            };
            request.Headers.Add("X-Forwarded-For", address);
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await SignInFrom("192.0.2.10"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await SignInFrom("192.0.2.10"));
        Assert.Equal(HttpStatusCode.OK, await SignInFrom("192.0.2.11"));
    }
}