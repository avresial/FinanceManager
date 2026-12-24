using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Domain.Shared.ExternalServices.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FinanceManager.Infrastructure.Features.Administration.Services;

internal sealed class ExternalServiceConfigService(
    IServiceScopeFactory scopeFactory,
    IOptions<StockApiOptions> stockApiDefaults,
    IOptions<OpenFigiOptions> openFigiDefaults,
    IOptions<EodhdOptions> eodhdDefaults,
    IOptions<TwelveDataOptions> twelveDataDefaults) : IExternalServiceConfigService
{
    private volatile List<ExternalServiceConfiguration>? _cache;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async ValueTask<ExternalServiceConfiguration> GetServiceAsync(string serviceName, CancellationToken ct = default) =>
        Find(await GetCachedAsync(ct), serviceName);

    public async ValueTask<ExternalServiceConfiguration> GetStoredServiceAsync(string serviceName, CancellationToken ct = default) =>
        Find(await LoadAsync(ct), serviceName);

    public async Task SaveServiceAsync(ExternalServiceConfiguration config, CancellationToken ct = default)
    {
        await MainDatabase.RunAsync(async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IExternalServiceConfigRepository>();
            await repo.SaveAsync(config, ct);
            return true;
        });
        await InvalidateCacheAsync();
    }

    private async Task<List<ExternalServiceConfiguration>> GetCachedAsync(CancellationToken ct)
    {
        // Read into a local: a save may clear the field at any time.
        var cached = _cache;
        if (cached is not null)
            return cached;

        await _lock.WaitAsync(ct);
        try
        {
            return _cache ??= await LoadAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    // The configuration is shared by all users, so it is never read from the database of the request.
    private Task<List<ExternalServiceConfiguration>> LoadAsync(CancellationToken ct) =>
        MainDatabase.RunAsync(async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IExternalServiceConfigRepository>();
            return await repo.GetAllAsync(ct);
        });

    // Not cancellable: once the save succeeded, the cache must be cleared even if the request ended.
    private async Task InvalidateCacheAsync()
    {
        await _lock.WaitAsync(CancellationToken.None);
        try { _cache = null; }
        finally { _lock.Release(); }
    }

    private ExternalServiceConfiguration Find(List<ExternalServiceConfiguration> configs, string serviceName) =>
        configs.FirstOrDefault(s => s.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase))
            ?? BuildDefault(serviceName);

    private ExternalServiceConfiguration BuildDefault(string serviceName) => serviceName switch
    {
        "AlphaVantage" => new ExternalServiceConfiguration
        {
            ServiceName = "AlphaVantage",
            BaseUrl = stockApiDefaults.Value.BaseUrl,
            ApiKey = stockApiDefaults.Value.ApiKey,
            IsEnabled = true,
        },
        "OpenFigi" => new ExternalServiceConfiguration
        {
            ServiceName = "OpenFigi",
            BaseUrl = openFigiDefaults.Value.BaseUrl,
            ApiKey = openFigiDefaults.Value.ApiKey,
            IsEnabled = true,
        },
        "Eodhd" => new ExternalServiceConfiguration
        {
            ServiceName = "Eodhd",
            BaseUrl = eodhdDefaults.Value.BaseUrl,
            ApiKey = eodhdDefaults.Value.ApiKey,
            IsEnabled = true,
        },
        "TwelveData" => new ExternalServiceConfiguration
        {
            ServiceName = "TwelveData",
            BaseUrl = twelveDataDefaults.Value.BaseUrl,
            ApiKey = twelveDataDefaults.Value.ApiKey,
            IsEnabled = twelveDataDefaults.Value.Enabled,
        },
        _ => new ExternalServiceConfiguration { ServiceName = serviceName, IsEnabled = true },
    };
}