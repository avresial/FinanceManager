namespace FinanceManager.Contracts.Transactions.Investments;

public sealed record InvestmentImportConflict(InvestmentTradeImportRow Row, int ExistingOccurrences);