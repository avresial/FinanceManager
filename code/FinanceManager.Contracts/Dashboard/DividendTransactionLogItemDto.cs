namespace FinanceManager.Contracts.Dashboard;

/// <summary>A recorded dividend payment: cash received in the payout currency, kept apart from balances.</summary>
public record DividendTransactionLogItemDto(long Id, long AssetListingId, string HoldingName, string Ticker,
    DateOnly PaymentDate, decimal Amount, string Currency, string? Notes)
    : TransactionLogItemDto;