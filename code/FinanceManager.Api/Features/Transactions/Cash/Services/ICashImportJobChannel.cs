namespace FinanceManager.Api.Features.Transactions.Cash.Services;

public interface ICashImportJobChannel
{
    ValueTask QueueJob(CashImportJobRequest request, CancellationToken cancellationToken = default);
    IAsyncEnumerable<CashImportJobRequest> ReadAll(CancellationToken cancellationToken);
}