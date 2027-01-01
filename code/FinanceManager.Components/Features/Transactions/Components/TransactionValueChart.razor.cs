using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Components;

/// <summary>The combined value chart and the header that follows the day under the finger, mouse or arrow keys.</summary>
public partial class TransactionValueChart : ComponentBase, IAsyncDisposable
{
    private const int _daysPerPage = 7;
    // A bigger change started from next to nothing, so its percentage says nothing either.
    private const decimal _maxPercent = 1_000m;

    private ElementReference _element;
    private DotNetObjectReference<TransactionValueChart>? _reference;
    private IJSObjectReference? _module;
    private IJSObjectReference? _pointer;
    private bool _disposed;
    private TransactionValueChartModel? _shown;
    private int? _day;
    private int? _spokenDay;

    [Parameter, EditorRequired] public TransactionValueChartModel Model { get; set; } = default!;
    [Parameter] public bool IsMobile { get; set; }

    [Inject] public required IJSRuntime JS { get; set; }

    private TransactionDailyValuePointDto Shown => Model.Points[_day ?? ^1];

    private int SpokenDay => _spokenDay ?? Model.Days - 1;

    private string Spoken
    {
        get
        {
            var point = Model.Points[SpokenDay];
            List<string> texts = [DayName(point), point.Total is decimal total ? MoneyFormatter.Format(total, Model.Values.Currency) : "no value"];
            if (Model.Parts.Count > 1)
                texts.AddRange(Model.Parts.Select(part => $"{part.Name} {(part.On(point) is decimal amount ? MoneyFormatter.FormatNumber(amount) : "unknown")}"));
            if (point.Capital is decimal capital) texts.Add($"Capital {MoneyFormatter.FormatNumber(capital)}");
            if (point.Benchmark is decimal benchmark) texts.Add($"{Model.Values.BenchmarkName} {MoneyFormatter.FormatNumber(benchmark)}");
            if (point.IsPartial) texts.Add(LeftOutOn(point));
            return string.Join(", ", texts);
        }
    }

    // Four full amounts only fit a phone in the smaller text.
    private bool IsLong => Model.Parts.Sum(part => part.On(Shown) is decimal amount ? MoneyFormatter.FormatNumber(amount).Length : 8) > 37;

    /// <summary>What the total leaves out, on its last day or only on earlier ones; null when it is complete.</summary>
    private string? LeftOut
    {
        get
        {
            List<string> names = [.. Model.Values.MissingCurrencies, .. Model.Values.MissingHoldings.Select(holding => holding.Name)];
            if (names.Count == 0 || !(Model.Values.Opening?.IsPartial == true || Model.Points.Any(point => point.IsPartial))) return null;

            var what = names.Count > 2 ? $"{names[0]} and {names.Count - 1} more" : string.Join(" and ", names);
            if (!Shown.IsPartial) return $"Earlier days without {what}";

            return (Model.Values.MissingCurrencies.Count, Model.Values.MissingHoldings.Count) switch
            {
                ( > 0, > 0) => $"Without {what}",
                ( > 0, _) => $"Without {what}: no exchange rate",
                _ when Shown.Investments is null && Model.OnlyKind is null => $"Without investments: {what} {(names.Count > 1 ? "have" : "has")} no price",
                _ => $"Without {what}: no price",
            };
        }
    }

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(_shown, Model)) return;
        _shown = Model;
        _day = _spokenDay = null;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        _reference = DotNetObjectReference.Create(this);
        _module = await JS.InvokeAsync<IJSObjectReference>("import", "./_content/FinanceManager.Components/Features/Transactions/Components/TransactionValueChart.razor.js");
        if (!_disposed) _pointer = await _module.InvokeAsync<IJSObjectReference>("attach", _element, _reference);
        if (_disposed) await DetachAsync();
    }

    /// <summary>Shows the day under the pointer, or the last day when it left.</summary>
    [JSInvokable]
    public void SelectDay(int? day)
    {
        // The pointer can still report a day of a range that was just replaced by a shorter one.
        _day = day is int chosen ? Math.Clamp(chosen, 0, Model.Days - 1) : null;
        if (day is null) _spokenDay = null;
        StateHasChanged();
    }

    /// <summary>Moves along the days with a key the browser script already claimed.</summary>
    [JSInvokable]
    public void MoveDay(string key)
    {
        var last = Model.Days - 1;
        var day = _day ?? last;
        _day = key switch
        {
            "ArrowLeft" or "ArrowDown" => Math.Max(0, day - 1),
            "ArrowRight" or "ArrowUp" => Math.Min(last, day + 1),
            "PageDown" => Math.Max(0, day - _daysPerPage),
            "PageUp" => Math.Min(last, day + _daysPerPage),
            "Home" => 0,
            "End" => last,
            _ => null,
        };
        _spokenDay = _day;
        StateHasChanged();
    }

    private decimal? Gain(TransactionDailyValuePointDto point) => point.Total - point.Capital;

    private static string DayName(TransactionDailyValuePointDto point) => DateFormatter.Format(point.Date);

    private string LeftOutOn(TransactionDailyValuePointDto point)
    {
        List<string> unknown = [.. Model.Parts.Where(part => part.On(point) is null).Select(part => part.Name.ToLowerInvariant())];
        return unknown.Count > 0 ? $"without {string.Join(", ", unknown)}" : "incomplete";
    }

    private string MissingReason(TransactionValuePart part) =>
        Model.Values.MissingHoldings.Any(holding => holding.Kind == part.Kind) ? "No price" : "No rate";

    private static string Amount(decimal? amount) => amount is decimal known ? MoneyFormatter.FormatNumber(known) : "–";

    private static string? SignClass(decimal change) => change switch { > 0 => "mud-success-text", < 0 => "mud-error-text", _ => null };

    private static string ChangeText(decimal change, decimal? from)
    {
        var text = MoneyFormatter.FormatSigned(change);
        return from is decimal start && Percentage.Of(change, Math.Abs(start)) is decimal percent && Math.Abs(percent) < _maxPercent
            ? $"{text} · {percent.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture)}%"
            : text;
    }

    private async Task DetachAsync()
    {
        try
        {
            if (_pointer is not null)
            {
                await _pointer.InvokeVoidAsync("detach");
                await _pointer.DisposeAsync();
            }
            if (_module is not null) await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The page is gone, and its listeners with it.
        }
        _reference?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await DetachAsync();
    }
}