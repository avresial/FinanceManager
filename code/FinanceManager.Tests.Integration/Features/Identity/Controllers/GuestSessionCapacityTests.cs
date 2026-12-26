using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Application.Commands.Login;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.Extensions.DependencyInjection;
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
    protected override void ConfigureServices(IServiceCollection services) =>
        services.Configure<GuestSessionOptions>(x => x.MaxActiveSessions = 2);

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
            Assert.InRange(x.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromMinutes(55), TimeSpan.FromHours(1));
        });

        // The admitted sessions keep working while others are refused.
        var admitted = await responses.First(x => x.StatusCode == HttpStatusCode.OK)
            .Content.ReadFromJsonAsync<LoginResponseModel>(TestContext.Current.CancellationToken);
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admitted!.AccessToken);
        var currencies = await Client.GetAsync("api/Currency/GetAll", TestContext.Current.CancellationToken);
        Client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.OK, currencies.StatusCode);
    }
}
