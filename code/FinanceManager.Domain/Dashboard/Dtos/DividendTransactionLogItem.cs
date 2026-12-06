using FinanceManager.Domain.Portfolio.Dividends.Dtos;

namespace FinanceManager.Domain.Dashboard.Dtos;

public record DividendTransactionLogItem(DividendPaymentDto Payment) : TransactionLogItem;