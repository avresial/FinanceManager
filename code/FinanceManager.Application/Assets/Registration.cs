using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Backfill;
using FinanceManager.Domain.Assets.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FinanceManager.Application.Assets;

internal static class Registration
{
    public static IServiceCollection AddAssetsApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IPriceQuoteIngestionService, PriceQuoteIngestionService>()
                .AddScoped<IInvestmentPriceProvider, InvestmentPriceProvider>()
                .AddScoped<ManualPriceService>()
                .AddScoped<MissingPriceService>()
                .AddSingleton<MissingPriceFetchJob>()
                .AddSingleton<PriceUpdateTurn>()
                .AddScoped<IInvestmentPriceBackfillService, InvestmentPriceBackfillService>()
                .AddScoped<IBackfillService, StockPriceBackfillService>()
                .AddScoped<InvestmentInstrumentDiscoveryService>()
                .AddScoped<IInvestmentInstrumentDiscoveryService>(sp => sp.GetRequiredService<InvestmentInstrumentDiscoveryService>())
                .AddScoped<IInvestmentInstrumentSearchService, InvestmentInstrumentSearchService>()
                .AddScoped<MarketDataSymbolResolutionService>()
                .AddScoped<IInstrumentImportService, InstrumentImportService>()
                .AddScoped<AdminAssetDiscoveryService>()
                .AddScoped<IncompleteAssetQueueService>();

        return services;
    }
}