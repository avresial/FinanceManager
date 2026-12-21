using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Dashboard.Components;

public partial class TransactionHistoryRow : ComponentBase
{
    [Parameter, EditorRequired] public required TransactionHistoryItem Item { get; set; }
    [Parameter] public IReadOnlyList<TransactionHistoryItem>? LoadedItems { get; set; }
    [Parameter] public int? UserId { get; set; }
    [Parameter] public bool IsMobile { get; set; }

    /// <summary>Cash rows: true when the other cash rows of the day share this time, so it is not repeated.</summary>
    [Parameter] public bool SiblingsShareSameTime { get; set; }

    /// <summary>Bond rows: the bond definition, once loaded, for the valuation details.</summary>
    [Parameter] public BondDetails? BondDetails { get; set; }

    /// <summary>Investment rows: the trade's valuation, once loaded.</summary>
    [Parameter] public InvestmentTransactionValuationDto? Valuation { get; set; }

    [Parameter] public EventCallback<InvestmentTransactionDto> OnEditInvestment { get; set; }
    [Parameter] public EventCallback<InvestmentTransactionDto> OnDeleteInvestment { get; set; }
    [Parameter] public EventCallback<DividendPaymentDto> OnEditDividend { get; set; }
    [Parameter] public EventCallback<DividendPaymentDto> OnDeleteDividend { get; set; }
}