using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FinanceManager.Api.Features.Assets.Controllers;

[Route("api/admin/assets/prices/providers")]
[Authorize(Roles = "Admin")]
[ApiController]
[Tags("Admin - Assets")]
public sealed class MissingPriceProviderMetadataController(
    IStockPriceSource priceSource,
    IExternalServiceConfigService configService,
    IOptions<StockApiOptions> alphaVantageOptions,
    IOptions<TwelveDataOptions> twelveDataOptions) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<MissingPriceProviderMetadata>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<MissingPriceProviderMetadata>>> Get(CancellationToken ct)
    {
        var supported = Enum.GetValues<MarketDataProvider>()
            .Where(provider => provider != MarketDataProvider.Manual && priceSource.GetPriority(provider) != int.MaxValue)
            .Order()
            .ToArray();
        var providers = new List<MissingPriceProviderMetadata>(supported.Length);
        foreach (var provider in supported)
        {
            var configuration = await configService.GetServiceAsync(provider.ToString(), ct);
            var metadata = provider switch
            {
                MarketDataProvider.AlphaVantage => ((int?)alphaVantageOptions.Value.DailyRequestLimit, (string?)"requests"),
                MarketDataProvider.TwelveData => ((int?)twelveDataOptions.Value.DailyCreditLimit, (string?)"credits"),
                _ => ((int?)null, (string?)null)
            };
            var (limit, unit) = metadata;
            providers.Add(new(provider, limit, unit, configuration.IsEnabled, !string.IsNullOrWhiteSpace(configuration.ApiKey)));
        }

        return Ok(providers);
    }
}