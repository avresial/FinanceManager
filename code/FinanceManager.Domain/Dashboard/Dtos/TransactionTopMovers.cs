namespace FinanceManager.Domain.Dashboard.Dtos;

/// <summary>
/// The largest inflows and outflows of a filtered range, ranked by value in <see cref="Currency"/> (the owner's settings currency).
/// <see cref="UnrankedCurrencies"/> lists the currencies whose entries were left out because no exchange rate was found;
/// <see cref="UnpricedTrades"/> counts the trades left out because they have no unit price.
/// </summary>
public record TransactionTopMovers(string Currency, IReadOnlyList<TransactionMover> Inflows, IReadOnlyList<TransactionMover> Outflows,
    IReadOnlyList<string> UnrankedCurrencies, int UnpricedTrades = 0);