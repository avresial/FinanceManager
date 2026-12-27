using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Tests.Integration.Shared;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Assets.Controllers;

[Trait("Category", "Integration")]
public sealed class MissingPriceProviderMetadataControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const string _url = "api/admin/assets/prices/providers";

    [Fact]
    public async Task OnlyAdminsCanReadProviderLimits()
    {
        var ct = TestContext.Current.CancellationToken;
        ClearAuthorization();
        using var unauthorized = await Client.GetAsync(_url, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        Authorize("user", 2, UserRole.User);
        using var forbidden = await Client.GetAsync(_url, ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        Authorize("admin", 1, UserRole.Admin);
        var providers = await Client.GetFromJsonAsync<List<MissingPriceProviderMetadata>>(_url, ct);
        Assert.NotNull(providers);
        var alphaVantage = Assert.Single(providers, provider => provider.Provider == MarketDataProvider.AlphaVantage);
        Assert.Equal(25, alphaVantage.DailyLimit);
        Assert.Equal("requests", alphaVantage.DailyLimitUnit);
    }
}
