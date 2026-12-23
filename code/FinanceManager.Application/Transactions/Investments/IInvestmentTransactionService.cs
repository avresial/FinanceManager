using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;

namespace FinanceManager.Application.Transactions.Investments;

public interface IInvestmentTransactionService
{
    /// <summary>Adds an unlinked trade to the owner's pooled portfolio with the same validation and import pipeline.</summary>
    Task<InvestmentTransactionDto> AddOwnerAsync(
        CreateInvestmentTradeRequest request,
        long userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds trades of existing listings with the checks and errors of <see cref="AddOwnerAsync"/>, but saves them together. One that
    /// cannot be saved does not stop the others.
    /// </summary>
    /// <returns>For every request, in the same order, why it was not saved, or <c>null</c> when it was.</returns>
    Task<IReadOnlyList<Exception?>> AddOwnerBatchAsync(
        IReadOnlyList<CreateInvestmentTradeRequest> requests,
        long userId,
        CancellationToken cancellationToken = default);

    /// <summary>Adds a trade from a server-resolved discovery result without relying on the Add dialog's cached token.</summary>
    Task<InvestmentTransactionDto> AddDiscoveredOwnerAsync(
        CreateInvestmentTradeRequest request,
        long userId,
        InstrumentDiscoveryResultDto instrument,
        CancellationToken cancellationToken = default);
}