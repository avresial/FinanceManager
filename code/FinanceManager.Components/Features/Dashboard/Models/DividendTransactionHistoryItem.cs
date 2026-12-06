using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;

namespace FinanceManager.Components.Features.Dashboard.Models;

public record DividendTransactionHistoryItem(DividendPaymentDto Payment) : TransactionHistoryItem
{
    public override TransactionKind Kind => TransactionKind.Dividend;
    public override long EntryId => Payment.Id;

    // Payments are date-only and the feed places them at UTC midnight, like trades.
    public override DateTime Date => Payment.PaymentDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
}