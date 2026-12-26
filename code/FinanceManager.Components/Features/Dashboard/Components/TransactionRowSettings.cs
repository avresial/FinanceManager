using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using Microsoft.AspNetCore.Components;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components;

internal readonly record struct TransactionRowSettings(int? UserId, bool IsMobile, bool ReadOnly,
    EventCallback<InvestmentTransactionDto> OnEditInvestment, EventCallback<InvestmentTransactionDto> OnDeleteInvestment,
    EventCallback<DividendPaymentDto> OnEditDividend, EventCallback<DividendPaymentDto> OnDeleteDividend)
{
    // An expanded bond accrues by UTC day. Numeric detail fields use the current culture.
    private DateTime Today { get; } = DateTime.UtcNow.Date;
    private CultureInfo Culture { get; } = CultureInfo.CurrentCulture;
}