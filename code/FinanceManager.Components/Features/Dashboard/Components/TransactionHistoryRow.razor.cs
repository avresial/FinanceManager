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
    [Parameter] public int? UserId { get; set; }
    [Parameter] public bool IsMobile { get; set; }

    /// <summary>Cash and bond rows: no edit or delete. Trade and dividend rows offer them only when their callbacks are set.</summary>
    [Parameter] public bool ReadOnly { get; set; }

    /// <summary>Bond rows: the bond definition, once loaded, for the valuation details.</summary>
    [Parameter] public BondDetails? BondDetails { get; set; }

    /// <summary>Investment rows: the trade's valuation, once loaded.</summary>
    [Parameter] public InvestmentTransactionValuationDto? Valuation { get; set; }

    [Parameter] public EventCallback<InvestmentTransactionDto> OnEditInvestment { get; set; }
    [Parameter] public EventCallback<InvestmentTransactionDto> OnDeleteInvestment { get; set; }
    [Parameter] public EventCallback<DividendPaymentDto> OnEditDividend { get; set; }
    [Parameter] public EventCallback<DividendPaymentDto> OnDeleteDividend { get; set; }

    private TransactionRowSnapshot? _snapshot;
    private TransactionRowSettings _settings;
    private bool _changed;

    protected override void OnParametersSet()
    {
        var settings = new TransactionRowSettings(UserId, IsMobile, ReadOnly, OnEditInvestment, OnDeleteInvestment, OnEditDividend, OnDeleteDividend);
        _changed = !_settings.Equals(settings) || _snapshot?.Matches(Item, BondDetails, Valuation) != true;
        if (!_changed) return;
        _settings = settings;
        _snapshot = new(Item, BondDetails, Valuation);
    }

    protected override bool ShouldRender() => _changed;
}