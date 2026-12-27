using FinanceManager.Domain.Dashboard.Dtos;

namespace FinanceManager.Domain.Dashboard.Services;

public interface ITransactionLogService
{
    const int MaxBatchSize = 850;

    /// <summary>
    /// Whether the user has recorded anything at all: a cash entry, a bond entry, a trade or a dividend payment.
    /// Each source is probed with a short-circuiting existence query, so no history is read.
    /// </summary>
    Task<bool> HasAny(int userId, CancellationToken cancellationToken = default);

    Task<TransactionLogItemsPage> GetItemsPage(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stream up to <paramref name="maxItems"/> merged transactions in keyset order, starting with a small read per source
    /// and refilling only each exhausted source incrementally in bounded chunks.
    /// </summary>
    IAsyncEnumerable<TransactionLogItem> StreamItems(int userId, TransactionLogQuery query, int maxItems, CancellationToken cancellationToken = default);

    /// <summary>
    /// The net change of every transaction in the query's range that matches its kind, currency and search filters, as one line per kind and
    /// currency: cash per currency, all bonds as one line of units, trades by cash impact per trade currency. The page size and cursor are ignored.
    /// </summary>
    Task<List<TransactionRangeChange>> GetRangeChange(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// The distinct UTC days, ascending, with at least one transaction in the query's range that matches its filters: the days
    /// <see cref="GetItemsPage"/> would list rows under. The page size and cursor are ignored.
    /// </summary>
    Task<List<DateOnly>> GetDays(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default);

    /// <summary>The currencies of the user's own transactions, sorted, for the currency filter options.</summary>
    Task<List<string>> GetCurrencies(int userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The names of the labels on the user's own cash, bond and trade entries, trimmed, de-duplicated case-insensitively
    /// and sorted, for the label filter options. Labels only other users carry are never listed.
    /// </summary>
    Task<List<string>> GetLabelNames(int userId, CancellationToken cancellationToken = default);
}