using FinanceManager.Domain.Shared.ExternalServices.Entities;

namespace FinanceManager.Application.Shared.ExternalServices;

public interface IExternalServiceConfigService
{
    ValueTask<ExternalServiceConfiguration> GetServiceAsync(string serviceName, CancellationToken ct = default);

    /// <summary>Reads the stored configuration past any cache, for decisions about what gets saved.</summary>
    ValueTask<ExternalServiceConfiguration> GetStoredServiceAsync(string serviceName, CancellationToken ct = default) =>
        GetServiceAsync(serviceName, ct);

    Task SaveServiceAsync(ExternalServiceConfiguration config, CancellationToken ct = default);
}