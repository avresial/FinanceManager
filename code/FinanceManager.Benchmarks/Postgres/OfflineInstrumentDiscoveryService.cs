using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Domain.Assets.Discovery;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>Finds nothing outside the catalog, so an import never waits for a provider.</summary>
internal sealed class OfflineInstrumentDiscoveryService : IInvestmentInstrumentDiscoveryService
{
    public Task<IReadOnlyList<InstrumentDiscoveryResultDto>> SearchAsync(string query, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<InstrumentDiscoveryResultDto>>([]);

    public Task<IReadOnlyList<InstrumentDiscoveryResultDto>> DiscoverListingsAsync(string? isin, string? shareClassFigi, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<InstrumentDiscoveryResultDto>>([]);
}