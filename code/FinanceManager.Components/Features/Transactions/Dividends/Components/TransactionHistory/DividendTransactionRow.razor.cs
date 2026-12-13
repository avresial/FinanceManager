using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Dividends.Components.TransactionHistory;

public partial class DividendTransactionRow : ComponentBase
{
    [Parameter, EditorRequired] public required DividendPaymentDto Payment { get; set; }
    [Parameter] public bool IsMobile { get; set; }
    [Parameter] public EventCallback<DividendPaymentDto> OnEdit { get; set; }
    [Parameter] public EventCallback<DividendPaymentDto> OnDelete { get; set; }

    private bool _expanded;

    // A payout is cash in, shown to its stored precision as the old dividend list did.
    private string CashReceived => AmountSign.PrefixFor(Payment.Amount) + MoneyFormatter.FormatPrecise(Payment.Amount, Payment.Currency);

    private void ToggleExpanded() => _expanded = !_expanded;

    private Task OnEditClicked() => OnEdit.InvokeAsync(Payment);

    private Task OnDeleteClicked() => OnDelete.InvokeAsync(Payment);
}