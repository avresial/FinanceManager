using FinanceManager.Api.Features.Assets.Controllers;
using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;

namespace FinanceManager.Tests.Unit.Api.Features.Assets.Controllers;

[Trait("Category", "Unit")]
public sealed class MissingPriceProviderMetadataControllerTests
{
    [Fact]
    public async Task Get_ReturnsOnlySupportedSourcesAndTheirConfiguredDailyLimitsWithoutSecrets()
    {
        var source = new Mock<IStockPriceSource>();
        source.Setup(x => x.GetPriority(It.IsAny<MarketDataProvider>())).Returns((MarketDataProvider provider) => provider switch
        {
            MarketDataProvider.AlphaVantage => 0,
            MarketDataProvider.TwelveData => 1,
            MarketDataProvider.Eodhd => 2,
            _ => int.MaxValue
        });
        var config = new Mock<IExternalServiceConfigService>();
        config.Setup(x => x.GetServiceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string name, CancellationToken _) => new ValueTask<ExternalServiceConfiguration>(new ExternalServiceConfiguration
            {
                ServiceName = name,
                ApiKey = "private-key",
                IsEnabled = name != "Eodhd"
            }));
        var controller = new MissingPriceProviderMetadataController(
            source.Object,
            config.Object,
            Options.Create(new StockApiOptions { DailyRequestLimit = 19 }),
            Options.Create(new TwelveDataOptions { DailyCreditLimit = 731 }));

        var response = await controller.Get(CancellationToken.None);
        var providers = Assert.IsType<OkObjectResult>(response.Result).Value;
        var metadata = Assert.IsAssignableFrom<IReadOnlyList<FinanceManager.Domain.Assets.Dtos.MissingPriceProviderMetadata>>(providers);

        Assert.Collection(metadata,
            alpha =>
            {
                Assert.Equal(MarketDataProvider.AlphaVantage, alpha.Provider);
                Assert.Equal(19, alpha.DailyLimit);
                Assert.Equal("requests", alpha.DailyLimitUnit);
                Assert.True(alpha.IsEnabled);
                Assert.True(alpha.HasApiKey);
            },
            twelveData =>
            {
                Assert.Equal(MarketDataProvider.TwelveData, twelveData.Provider);
                Assert.Equal(731, twelveData.DailyLimit);
                Assert.Equal("credits", twelveData.DailyLimitUnit);
                Assert.True(twelveData.IsEnabled);
                Assert.True(twelveData.HasApiKey);
            },
            eodhd =>
            {
                Assert.Equal(MarketDataProvider.Eodhd, eodhd.Provider);
                Assert.Null(eodhd.DailyLimit);
                Assert.Null(eodhd.DailyLimitUnit);
                Assert.False(eodhd.IsEnabled);
                Assert.True(eodhd.HasApiKey);
            });
    }
}