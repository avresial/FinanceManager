using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>
/// The "before" side of the investment import: adds every trade with its own production <c>AddOwnerAsync</c> call, as the import
/// did before it saved trades together.
/// </summary>
internal sealed class PerTradeSaveService(InvestmentTransactionService inner) : IInvestmentTransactionService
{
    public Task<InvestmentTransactionDto> AddOwnerAsync(CreateInvestmentTradeRequest request, long userId, CancellationToken cancellationToken = default) =>
        inner.AddOwnerAsync(request, userId, cancellationToken);

    public Task<InvestmentTransactionDto> AddDiscoveredOwnerAsync(
        CreateInvestmentTradeRequest request, long userId, InstrumentDiscoveryResultDto instrument, CancellationToken cancellationToken = default) =>
        inner.AddDiscoveredOwnerAsync(request, userId, instrument, cancellationToken);

    public async Task<IReadOnlyList<Exception?>> AddOwnerBatchAsync(
        IReadOnlyList<CreateInvestmentTradeRequest> requests, long userId, CancellationToken cancellationToken = default)
    {
        foreach (var request in requests)
            await inner.AddOwnerAsync(request, userId, cancellationToken);
        return new Exception?[requests.Count];
    }
}