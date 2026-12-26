using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Contracts.Transactions.Investments;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Investments.Components.TransactionHistory;

public partial class InvestmentTransactionRow
{
    [Parameter] public required InvestmentTransactionDto Transaction { get; set; }
    [Parameter] public IReadOnlyList<TransactionHistoryItem>? LoadedItems { get; set; }
    [Parameter] public bool IsMobile { get; set; }

    /// <summary>Valuation/performance figures for this transaction (Buy only); null when not available.</summary>
    [Parameter] public InvestmentTransactionValuationDto? Valuation { get; set; }
    [Parameter] public EventCallback<InvestmentTransactionDto> OnEdit { get; set; }
    [Parameter] public EventCallback<InvestmentTransactionDto> OnDelete { get; set; }

    private bool _expanded;

    private string TypeLabel => Transaction.Type == InvestmentTransactionTypeDto.Sell ? "Sell" : "Buy";

    private decimal GrossValue => Transaction.Quantity * Transaction.UnitPrice;

    // Performance tiles apply to purchases only, and only once the server has priced the position.
    private bool ShowValuation => Transaction.Type == InvestmentTransactionTypeDto.Buy && Valuation is not null;

    // Buy is a cash outflow (negative), sell is a cash inflow (positive). Fees always reduce the cash impact.
    private decimal CashImpact => InvestmentCashImpact.Of(Transaction);

    private string AccessibleName => $"{TypeLabel} {Transaction.Ticker}, {DateFormatter.Format(Transaction.TradeDate)}, " +
        $"cash impact {MoneyFormatter.FormatSigned(CashImpact, Transaction.Currency)}" +
        (Transaction.UnitPrice <= 0 ? ", price cannot be obtained" : "");

    private TransactionTrendPlot? PriceTrend(IReadOnlyList<TransactionHistoryItem>? items)
    {
        if (items is null || string.IsNullOrWhiteSpace(Transaction.Ticker)) return null;
        var trades = items.OfType<InvestmentTransactionHistoryItem>().Select(item => item.Transaction)
            .Where(t => t.UnitPrice > 0 && t.Ticker.Equals(Transaction.Ticker, StringComparison.OrdinalIgnoreCase)
                && t.Currency.Equals(Transaction.Currency, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.TradeDate).ThenBy(t => t.Id).ToList();
        var marker = trades.FindIndex(t => t.Id == Transaction.Id);
        return trades.Count >= 3 && marker >= 0
            ? TransactionTrendPlot.Create([.. trades.Select(t => (double)t.UnitPrice)], marker)
            : null;
    }

    private bool ShowGainLoss => Transaction.Type == InvestmentTransactionTypeDto.Buy && Valuation is { HasCurrentPrice: true };

    private void ToggleExpanded() => _expanded = !_expanded;

    private Task OnEditClicked() => OnEdit.InvokeAsync(Transaction);

    private Task OnDeleteClicked() => OnDelete.InvokeAsync(Transaction);
}