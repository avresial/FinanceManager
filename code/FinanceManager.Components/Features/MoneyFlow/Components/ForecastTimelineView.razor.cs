using FinanceManager.Components.Features.MoneyFlow.Models;
using FinanceManager.Components.Shared.Helpers;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FinanceManager.Components.Features.MoneyFlow.Components;

/// <summary>Shows a forecast, or its outline while there is none yet, and keeps the chosen day.</summary>
public partial class ForecastTimelineView : ComponentBase
{
    // What two lines of the narrowest wide layout and of a small phone hold.
    private const int _wideCharacters = 132;
    private const int _narrowCharacters = 69;

    private const string _loadingPath = "M0 86H26V52H29V62H34V70H54V36H57V46H62V52H80V14H83V24H88V30H100";
    private static readonly string[] _loadingRows = ["7.4", "6", "6.5", "5.1", "9.4"];

    private ForecastTimeline? _shownTimeline;
    private ForecastPlot? _widePlot;
    private ForecastPlot? _narrowPlot;
    private DateOnly? _chosenDate;
    private ElementReference _slider;
    private bool _ignoreInput;
    // The focus came from a click on the chart, so it needs no ring until a key is used.
    private bool _isPointed;
    private string _announcement = string.Empty;

    /// <summary>The forecast; null while it loads.</summary>
    [Parameter, EditorRequired] public required ForecastTimeline? Timeline { get; set; }

    // Kept as a date, so a refresh that starts on a later day does not move it.
    private ForecastDay? Chosen
    {
        get
        {
            if (Timeline is not ForecastTimeline timeline || _chosenDate is not DateOnly date) return null;
            var offset = date.DayNumber - timeline.Start.Date.DayNumber;
            return offset > 0 && offset <= timeline.HorizonDays ? timeline.Days[offset] : null;
        }
    }
    private int ChosenOffset => Chosen?.Offset ?? 0;

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(Timeline, _shownTimeline)) return;
        // Without payments there is no slider to choose a day with, nor to go back to.
        if (Timeline is null or { Payments.Count: 0 } || (_shownTimeline is not null && _shownTimeline.HorizonDays != Timeline.HorizonDays)) _chosenDate = null;

        _shownTimeline = Timeline;
        _announcement = string.Empty;
        _widePlot = Timeline is null ? null : ForecastPlot.Create(Timeline, ForecastPlotLayout.Wide);
        _narrowPlot = Timeline is null ? null : ForecastPlot.Create(Timeline, ForecastPlotLayout.Narrow);
    }

    private void Choose(ForecastDay? day) => _chosenDate = day is null || day.Offset == 0 ? null : day.Date;

    private async Task ChooseOnChartAsync(ForecastDay day)
    {
        Choose(day == Chosen ? null : day);
        _isPointed = true;
        await FocusSliderAsync();
    }

    private void ChoosePayment(ForecastPayment payment)
    {
        var day = Timeline!.Days[payment.Offset];
        Choose(day == Chosen ? null : day);
        _announcement = SpokenDay(Chosen ?? Timeline.Start);
    }

    private async Task BackToStart()
    {
        Choose(null);
        await FocusSliderAsync();
    }

    // Escape takes the button away, so the focus must not stay on it.
    private Task OnBackKeyDown(KeyboardEventArgs args) => args.Key == "Escape" ? BackToStart() : Task.CompletedTask;

    // The arrow keys then go on from the day just chosen.
    private ValueTask FocusSliderAsync() => _slider.FocusAsync(preventScroll: true);

    private void OnSliderInput(int offset)
    {
        if (_ignoreInput)
            _ignoreInput = false;
        else
            Choose(Timeline!.Days[Math.Clamp(offset, 0, Timeline.HorizonDays)]);
    }

    // Page Down and Page Up go to the next and previous day with a payment. The browser then also moves its slider by a tenth;
    // that input is ignored and the binding puts the slider back.
    private void OnSliderKeyDown(KeyboardEventArgs args)
    {
        _isPointed = false;
        _ignoreInput = args.Key is "PageDown" or "PageUp";
        var day = args.Key switch
        {
            "PageDown" => Timeline!.PaymentDayAfter(ChosenOffset),
            "PageUp" => Timeline!.PaymentDayBefore(ChosenOffset) ?? Timeline.Start,
            _ => null
        };
        if (day is not null) Choose(day);
    }

    private void OnKeyDown(KeyboardEventArgs args)
    {
        if (args.Key != "Escape" || Chosen is null) return;
        Choose(null);
        _announcement = SpokenDay(Timeline!.Start);
    }

    private string DayCaption(ForecastDay day) => Timeline switch
    {
        { StartsToday: true } when day.Offset == 0 => $"Today, {DateFormatter.FormatDayMonth(day.Date)}",
        { StartsToday: true } => $"{ForecastText.ShortDay(day.Date)}, {ForecastText.Distance(day.Offset)}",
        _ when day.Offset == 0 => $"As of {DateFormatter.FormatDayMonth(day.Date)}",
        _ => ForecastText.ShortDay(day.Date)
    };

    private string SpokenDay(ForecastDay day)
    {
        var distance = Timeline!.StartsToday ? $", {ForecastText.Distance(day.Offset)}" : string.Empty;
        var payments = day.Payments.Count == 0
            ? "No payments"
            : string.Join(", ", day.Payments.Select(payment => $"{payment.Name} {MoneyFormatter.FormatSigned(payment.Amount)}"));
        return $"{ForecastText.SpokenDay(day.Date)}{distance}, balance {PaymentText.SpokenBalance(day.Balance, Timeline.Currency)}. {payments}";
    }

    private bool HasRoomForName(ForecastMonth month) => month.DayCount * ForecastPlotLayout.Narrow.DayWidth(Timeline!.HorizonDays) >= 36;
}