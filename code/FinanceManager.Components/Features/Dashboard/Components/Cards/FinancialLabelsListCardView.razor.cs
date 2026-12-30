using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

public partial class FinancialLabelsListCardView
{
    private List<LabelSpending> _rows = [];
    private decimal _total;

    [Inject] public required IDialogService Dialogs { get; set; }
    [Parameter] public string Height { get; set; } = "300px";
    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public bool HasError { get; set; }
    [Parameter] public string CurrencyShortName { get; set; } = "PLN";
    [Parameter] public int CurrencyId { get; set; }
    [Parameter] public List<LabelSpending> Data { get; set; } = [];
    [Parameter] public List<string> SkippedCurrencies { get; set; } = [];
    [Parameter] public DateTime EndDateTime { get; set; } = DateTime.UtcNow;
    [Parameter] public EventCallback OnRetry { get; set; }

    private string PeriodLabel => "Month to date · " + DateFormatter.FormatRange(CalendarMonth.Of(EndDateTime).Start(), EndDateTime);
    private string Headline => FormattableString.Invariant($"{100 * _rows[0].Value / _total:F1}% went to {_rows[0].Name}");
    private string BarWidth(LabelSpending row) => FormattableString.Invariant($"width:{100 * row.Value / _rows[0].Value:F2}%");

    protected override void OnParametersSet()
    {
        _rows = [.. Data.Where(x => x.Value > 0).OrderByDescending(x => x.Value)];
        _total = _rows.Sum(x => x.Value);
    }

    private Task OpenPayments(LabelSpending label) =>
        Dialogs.ShowAsync<LabelPaymentsDialog>(label.Name, new DialogParameters<LabelPaymentsDialog>
        {
            { x => x.LabelId, label.LabelId },
            { x => x.End, EndDateTime },
            { x => x.CurrencyId, CurrencyId },
            { x => x.CurrencyCode, CurrencyShortName },
        }, new DialogOptions { FullWidth = true, MaxWidth = MaxWidth.Small, CloseOnEscapeKey = true });
}