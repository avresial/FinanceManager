using FinanceManager.Application.Assets.Pricing;

namespace FinanceManager.Api.Features.Assets.Services;

public sealed class MissingPriceFetchBackgroundService(MissingPriceFetchJob job) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => job.WorkAsync(stoppingToken);
}