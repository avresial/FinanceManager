namespace FinanceManager.Contracts.Dashboard;

/// <summary>
/// The five largest inflows and outflows of a filtered range, ranked by value in <see cref="Currency"/>, the owner's settings currency.
/// <see cref="UnrankedCurrencies"/> names the currencies left out because no exchange rate was found; <see cref="UnpricedTrades"/> counts
/// the trades left out because they have no unit price.
/// </summary>
public record TransactionTopMoversDto(string Currency, List<TransactionMoverDto> Inflows, List<TransactionMoverDto> Outflows, List<string> UnrankedCurrencies,
    int UnpricedTrades = 0);