using ApexCharts;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.MoneyFlow.Entities;
using Microsoft.AspNetCore.Components;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

public partial class DistributionCardView
{
    // The chart fills .fm-distribution-chart, whose size the card's stylesheet sets by card width.
    private const string _chartSize = "100%";

    private string _view = DistributionViewToggle.TypeView;
    private List<DistributionSlice> _slices = [];
    private string _chartKey = string.Empty;
    // Highlighted row (from row or slice hover) and the slice selected through the chart API (row hover only).
    private int? _activeIndex;
    private int? _selectedIndex;
    private bool _otherExpanded;
    // The detail view lists amounts in more than one currency, so no total, share or donut is meaningful.
    private bool _mixedCurrencies;
    // Currencies other than the card's whose cash or bond amounts the type view adds up unconverted.
    private IReadOnlyList<string> _foreignCodes = [];
    private ApexChart<DistributionSlice>? _chart;
    private ApexChartOptions<DistributionSlice> _chartOptions = new();

    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;
    [Parameter] public string? InfoText { get; set; }
    [Parameter] public string? InfoAriaLabel { get; set; }
    [Parameter] public string SeriesName { get; set; } = string.Empty;
    [Parameter] public string ErrorText { get; set; } = "Could not load distribution.";
    [Parameter] public string Height { get; set; } = "300px";
    [Parameter] public bool HasError { get; set; }
    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public EventCallback OnRetry { get; set; }
    [Parameter] public string CurrencyShortName { get; set; } = "PLN";
    [Parameter] public List<NameValueResult> TypeData { get; set; } = [];
    [Parameter] public List<NameValueResult> DetailData { get; set; } = [];

    /// <summary>Shows the Type/Breakdown toggle. Off for cards with a single grouping, such as expenses by label.</summary>
    [Parameter] public bool ShowViewToggle { get; set; } = true;
    [Parameter] public string DetailViewLabel { get; set; } = "Breakdown";

    private bool IsDetailView => _view == DistributionViewToggle.DetailView;

    // A single category would render as a one-slice donut that carries no information, so the card shows only its summary row.
    private bool IsSingleCategory => _slices.Count == 1;

    // Without a chart the card is just its legend: a single category or amounts that cannot share one donut.
    private bool LegendOnly => IsSingleCategory || _mixedCurrencies;

    private string Money(decimal value, string? currencyCode) => MoneyFormatter.Format(value, currencyCode ?? CurrencyShortName);

    private decimal Total => Math.Round(_slices.Sum(x => x.Value), 2);

    // The total is in the one currency every slice is in, so a card whose rows are all USD does not label its total in the card's currency.
    private string TotalCurrency => _slices.Select(x => (x.CurrencyCode ?? CurrencyShortName).ToUpperInvariant()).Distinct().ToList() is [var only] ? only : CurrencyShortName;

    protected override void OnParametersSet() => BuildSlices();

    private async Task OnViewChangedAsync(string view)
    {
        _view = view;
        // Paint the toggle's new selection before the (heavier) chart rebuild, so the highlight never waits on the chart.
        StateHasChanged();
        await Task.Yield();
        BuildSlices();
        StateHasChanged();
    }

    private bool IsOwnCurrency(string? code) => code is null || string.Equals(code, CurrencyShortName, StringComparison.OrdinalIgnoreCase);

    private void BuildSlices()
    {
        var data = IsDetailView ? DetailData : TypeData;
        _mixedCurrencies = IsDetailView
            && data.Where(x => x.Value > 0).Select(x => (x.CurrencyCode ?? CurrencyShortName).ToUpperInvariant()).Distinct().Skip(1).Any();
        _foreignCodes = [.. DetailData
            .Where(x => x.Value > 0 && !IsOwnCurrency(x.CurrencyCode))
            .Select(x => x.CurrencyCode!.ToUpperInvariant())
            .Distinct()
            .Order()];
        var slices = DistributionSlices.Build(data, groupOther: !_mixedCurrencies);

        // Recreate the chart whenever the slices, their colours or the currency change, instead of patching
        // a live chart: ApexCharts reads colours from the options only when it is created. Unchanged input keeps
        // the same list so a parent re-render does not push a series update into the chart.
        var key = string.Join('|', slices.Select(x => $"{x.Name}:{x.Value.ToString(CultureInfo.InvariantCulture)}:{x.Color}:{x.Members.Count}:{x.CurrencyCode}"))
            + $"|{CurrencyShortName}|{string.Join(',', _foreignCodes)}|{_mixedCurrencies}";
        if (key == _chartKey) return;

        _slices = slices;
        _chartKey = key;
        _activeIndex = null;
        _selectedIndex = null;
        _otherExpanded = false;
        _chartOptions = new ApexChartOptions<DistributionSlice>
        {
            Chart = new Chart
            {
                Toolbar = new Toolbar { Show = false },
                Background = "transparent",
                // The chart is recreated on every view switch; animating each rebuild only delays the data.
                Animations = new Animations { Enabled = false },
            },
            Legend = new Legend { Show = false },
            DataLabels = new DataLabels { Enabled = false },
            Colors = [.. _slices.Select(x => x.Color)],
            // The default white slice borders look harsh on the dark theme.
            Stroke = new Stroke { Width = 0 },
            PlotOptions = new PlotOptions
            {
                Pie = new PlotOptionsPie
                {
                    ExpandOnClick = true,
                    Donut = new PlotOptionsDonut { Size = "74%", Labels = new DonutLabels { Show = false } },
                },
            },
            Tooltip = new Tooltip
            {
                // By default a donut tooltip is painted with the slice color, under white text.
                FillSeriesColor = false,
                Y = new TooltipY { Formatter = ChartHelper.GetCurrencyFormatter(TotalCurrency) },
            },
        };
    }

    // Each holding links to its transactions: stocks and bonds by name, cash by currency.
    private string? LinkHref(DistributionSlice slice)
    {
        if (!IsDetailView || slice.IsOther) return null;
        if (slice.CurrencyCode is string code && slice.Kind is null or "Cash") return $"/Transactions?currency={Uri.EscapeDataString(code)}";
        if (slice.Kind is "Stock" or "Bond" && slice.SourceName is string name) return $"/Transactions?search={Uri.EscapeDataString(name)}";
        return null;
    }

    private static string BarStyle(DistributionSlice slice) =>
        $"width:{slice.Percent.ToString("0.#", CultureInfo.InvariantCulture)}%;background:{slice.Color}";

    private void ToggleOther() => _otherExpanded = !_otherExpanded;

    // Hovering a row selects its slice, which pops the slice out of the donut; leaving deselects it again.
    // The row highlight renders before the chart's JS round trip so it never waits on the chart.
    private async Task OnRowEnterAsync(int index)
    {
        _activeIndex = index;
        StateHasChanged();
        if (_selectedIndex == index) return;
        if (_selectedIndex is int previous) await ToggleSliceAsync(previous);
        _selectedIndex = index;
        await ToggleSliceAsync(index);
    }

    private async Task OnRowLeaveAsync(int index)
    {
        if (_activeIndex == index)
        {
            _activeIndex = null;
            StateHasChanged();
        }
        if (_selectedIndex != index) return;
        _selectedIndex = null;
        await ToggleSliceAsync(index);
    }

    private async Task ToggleSliceAsync(int index)
    {
        if (_chart is not null && !LegendOnly)
            // Pie and donut charts address each slice as its own series.
            await _chart.ToggleDataPointSelectionAsync(index, null);
    }

    // Hovering a slice highlights its row only; the chart already shows its own hover state.
    private void OnSliceEnter(HoverData<DistributionSlice> hover)
    {
        if (hover.DataPointIndex < 0 || hover.DataPointIndex >= _slices.Count) return;
        _activeIndex = hover.DataPointIndex;
        StateHasChanged();
    }

    private void OnSliceLeave(HoverData<DistributionSlice> hover)
    {
        if (_activeIndex is null) return;
        _activeIndex = null;
        StateHasChanged();
    }
}