using FinanceManager.Domain.Dashboard.Dtos;

namespace FinanceManager.Domain.Dashboard.Services;

public interface ITransactionTopMoversService
{
    /// <summary>
    /// The five largest inflows and five largest outflows of every transaction in the query's range that matches its kind, currency, search,
    /// direction and label filters. Entries are ranked by value converted to the owner's settings currency at one rate per currency (the latest
    /// rate on or before the range end, looking back up to seven days); bonds are valued at units times their unit value. Entries in a currency
    /// without a rate are left out and that currency is reported. The page size and cursor are ignored.
    /// </summary>
    Task<TransactionTopMovers> GetTopMovers(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default);
}