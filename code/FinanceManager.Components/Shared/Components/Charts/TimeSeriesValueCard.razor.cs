using ApexCharts;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared.Charting;
using Microsoft.AspNetCore.Components;
using System.Globalization;

namespace FinanceManager.Components.Shared.Components.Charts;

/// <summary>
/// Shared dashboard time-series card: a MudCard with a value/delta readout header and a
/// full-bleed ApexCharts gradient-area chart (axes, gridlines, hover tooltip). Hovering
/// anywhere over the plot shows the nearest point's date and value in the tooltip. The four time-series cards (assets, net worth,
/// liabilities, investment type) are thin wrappers that load data and feed it in here.
/// </summary>
public partial class TimeSeriesValueCard
{
    private enum LoadState { Loading, Ready, Empty, Error }

    private ApexChart<TimeSeriesModel>? _chart;
    private ApexChartOptions<TimeSeriesModel>? _options;
    private string? _builtForAccent;
    private string? _builtForCurrency;

    // ApexCharts draws via JS interop only when the ApexChart component is first
    // rendered; feeding new Data into an already-rendered chart changes nothing on
    // screen. Track which chart instance drew which points so OnAfterRenderAsync can
    // ask the live chart to redraw when the series content actually changed
    // (e.g. the dashboard reloading all cards after a date-range change).
    private ApexChart<TimeSeriesModel>? _drawnChart;
    private List<(string Name, string Color, DateTime DateTime, decimal Value, bool IsMissing)> _drawnPoints = [];

    // What the card shows: the headline, the chart series, the axis and the tooltip all read this one
    // series, so they cannot disagree on sign. Debt is stored as a negative balance and is shown owed (positive).
    private IReadOnlyList<TimeSeriesModel> _plotted = [];

    /// <summary>Card title shown top-left (e.g. "Assets value over time").</summary>
    /// <summary>Extra attributes (such as <c>data-testid</c>) put on the card element.</summary>
    [Parameter(CaptureUnmatchedValues = true)] public Dictionary<string, object>? AdditionalAttributes { get; set; }
    [Parameter] public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Series points, ascending by <see cref="TimeSeriesModel.DateTime"/>. With <see cref="IsDebt"/> they are the
    /// stored (negative) balances; the card plots and prints them as positive amounts.
    /// </summary>
    [Parameter] public IReadOnlyList<TimeSeriesModel> Data { get; set; } = [];

    [Parameter] public IReadOnlyList<TimeSeriesOverlay> Overlays { get; set; } = [];
    /// <summary>Why an expected overlay is missing, shown under the caption.</summary>
    [Parameter] public string? OverlayNote { get; set; }
    [Parameter] public decimal? DeltaBaseline { get; set; }
    [Parameter] public string? Description { get; set; }

    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public bool HasError { get; set; }

    /// <summary>Invoked by the error-state "Retry" button. When unset, no button is shown.</summary>
    [Parameter] public EventCallback OnRetry { get; set; }

    /// <summary>Series + readout accent colour. Defaults to the brand gold.</summary>
    [Parameter] public string Accent { get; set; } = ColorsProvider.GetColors().First();

    [CascadingParameter(Name = "IsDarkMode")] public bool IsDarkMode { get; set; }
    private string ChartAccent => BalanceChartColors.ForTheme(Accent, IsDarkMode);

    /// <summary>
    /// When true a falling series is "good" (liabilities): the delta chip turns green while
    /// the line drops. The triangle/sign still follow the real direction of change.
    /// </summary>
    [Parameter] public bool DeltaPositiveWhenFalling { get; set; }

    /// <summary>
    /// The series is a negative balance that represents debt (liabilities). The card displays it as a
    /// positive amount owed in the headline, chart, axis and tooltip. The delta chip then
    /// describes the debt in plain terms ("Debt [down arrow] 400.00 PLN"): the arrow follows the debt amount
    /// (a balance moving toward zero is debt going down) and the colour follows good/bad (less debt
    /// is green). Only <see cref="Data"/> is flipped; <see cref="SummaryValue"/> and <see cref="Overlays"/> are shown as given.
    /// </summary>
    [Parameter] public bool IsDebt { get; set; }

    /// <summary>Holdings left out of the totals because a purchase could not be converted to the display currency.</summary>
    [Parameter] public int UnconvertedCount { get; set; }

    /// <summary>Adds the "Includes EUR, not converted" note when the series sums amounts in currencies other than the display one.</summary>
    [Parameter] public bool ShowUnconvertedNote { get; set; }

    /// <summary>Currency suffix for the readout / tooltip (e.g. "PLN").</summary>
    [Parameter] public string CurrencyShortName { get; set; } = "PLN";

    /// <summary>
    /// Optional hero value shown in the header. When set it overrides the latest-point value
    /// (e.g. a period total for the net cash flow card); hovering still reveals each point's
    /// value in the tooltip. When null the latest point is shown (net worth, closing balance, …).
    /// </summary>
    [Parameter] public decimal? SummaryValue { get; set; }

    [Parameter] public int UnpricedCount { get; set; }

    [Parameter] public IReadOnlyList<string> SkippedCurrencies { get; set; } = [];

    /// <summary>Caption shown beside <see cref="SummaryValue"/>.</summary>
    [Parameter] public string? SummaryCaption { get; set; }

    /// <summary>Card height; fills its grid cell. Default 250px (issue #284).</summary>
    [Parameter] public string Height { get; set; } = "250px";

    private string InfoText =>
        $"{(string.IsNullOrWhiteSpace(Title) ? "The value of this series" : $"The {Title}")} for the selected period. " +
        "Hover the chart to see the value on any date.";

    private LoadState State =>
        IsLoading ? LoadState.Loading
        : HasError && Data.Count == 0 ? LoadState.Error
        : Data.Count == 0 ? LoadState.Empty
        : LoadState.Ready;

    // An optional summary (e.g. a period total) overrides the latest-point hero.
    private bool ShowSummary => SummaryValue is not null;

    private decimal HeaderValue => ShowSummary ? SummaryValue!.Value : Shown.Value;

    private string CaptionText =>
        ShowSummary && !string.IsNullOrEmpty(SummaryCaption)
            ? SummaryCaption!
            : $"Current value {(char)0x00B7} " +
              DateFormatter.Format(Shown.DateTime.ToLocalTime());

    // The delta chip compares the shown point to the range start; that pairing is
    // meaningless next to a summary hero (a period sum), so it's hidden whenever a
    // summary value is supplied.
    private bool ShowDelta => DeltaBaseline.HasValue || (HasDelta && SummaryValue is null);

    // The point reflected in the header: the latest. Hovered points are read from the
    // tooltip; the header cannot follow them reliably because Blazor-ApexCharts' mouse-move
    // event reports the previously hovered index.
    private TimeSeriesModel Shown =>
        _plotted.Count == 0
            ? new TimeSeriesModel(DateTime.Today, 0m)
            : _plotted[^1];

    // Percent change is only meaningful when the range opens with a non-zero
    // baseline; from a zero baseline the change is undefined (division by zero),
    // so percentage chips are hidden. Debt chips use an amount and can start from zero.
    private bool HasDelta => Data.Count > 0 && (IsDebt || Data[0].Value != 0);

    // Percent change of the shown point versus the first point in range.
    private double DeltaPct =>
        _plotted.Count == 0 || _plotted[0].Value == 0
            ? 0
            : (double)((Shown.Value - _plotted[0].Value) / Math.Abs(_plotted[0].Value)) * 100;

    // Growth of the debt since the range start (positive = owing more).
    private decimal DebtChange => _plotted.Count == 0 ? 0m : Shown.Value - _plotted[0].Value;

    private bool DeltaIsUp => IsDebt ? DebtChange > 0 : DeltaPct >= 0;
    // A gain that rounds to 0.00 is neither good nor bad, so the chip stays neutral.
    private bool DeltaIsNeutral => DeltaBaseline is decimal baseline && Math.Round(HeaderValue - baseline, 2) == 0m;
    private bool DeltaIsGood => DeltaBaseline is decimal baseline ? HeaderValue >= baseline : IsDebt ? DebtChange <= 0 : DeltaPositiveWhenFalling ? DeltaPct <= 0 : DeltaPct >= 0;
    // Colors come from theme-aware tokens in time-series-card.css so the badge stays legible in light and dark mode.
    private string DeltaClass => DeltaIsNeutral ? "fm-tsvc-delta--neutral" : DeltaIsGood ? "fm-tsvc-delta--good" : "fm-tsvc-delta--bad";

    private string DeltaText
    {
        get
        {
            if (DeltaBaseline is decimal baseline)
            {
                // The change is measured against the cost basis of the open positions, not against the range start.
                var change = HeaderValue - baseline;
                var percent = baseline == 0
                    ? string.Empty
                    : string.Create(CultureInfo.InvariantCulture, $" · {change / Math.Abs(baseline):+0.0%;-0.0%;0.0%}");
                return $"All-time unrealized {MoneyFormatter.FormatSigned(change, CurrencyShortName)}{percent}";
            }
            if (IsDebt)
                return DebtChange == 0m
                    ? "Debt unchanged"
                    : $"Debt {(char)(DeltaIsUp ? 0x25B2 : 0x25BC)} {FormatMoney(Math.Abs(DebtChange))}";

            // Glyphs built from code points so the source stays pure-ASCII (encoding-safe):
            // U+25B2 up triangle / U+25BC down triangle / U+2212 minus sign.
            var glyph = ((char)(DeltaIsUp ? 0x25B2 : 0x25BC)).ToString();
            var sign = DeltaIsUp ? "+" : ((char)0x2212).ToString();
            return $"{glyph} {sign}{Math.Abs(DeltaPct).ToString("F1", CultureInfo.InvariantCulture)} %";
        }
    }

    protected override void OnParametersSet()
    {
        _plotted = IsDebt ? [.. Data.Select(point => new TimeSeriesModel(point.DateTime, -point.Value, point.Name))] : Data;

        if (_options is null || _builtForAccent != ChartAccent || _builtForCurrency != CurrencyShortName)
            BuildOptions();

        _options!.Colors = [ChartAccent, .. Overlays.Select(o => o.Color)];
        _options.Markers.Colors = _options.Colors;
        _options.Legend.Show = Overlays.Count > 0;
        _options.Fill.Type = [FillType.Gradient, .. Overlays.Select(_ => FillType.Solid)];
        ApplyYScale();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (State != LoadState.Ready || _chart is null) return;

        // Compare lazily and only materialize the points when they are actually stored.
        var points = _plotted.Select(p => (Title, ChartAccent, p.DateTime, p.Value, IsMissing: p.MissingBonds.Count > 0))
            .Concat(Overlays.SelectMany(s => s.Data.Select(p => (s.Name, s.Color, p.DateTime, p.Value, IsMissing: false))));
        if (!ReferenceEquals(_chart, _drawnChart))
        {
            // A freshly created chart instance (first render, or remounted after a
            // loading/empty/error state) has just drawn the current data itself.
            _drawnChart = _chart;
            _drawnPoints = points.ToList();
            return;
        }

        if (points.SequenceEqual(_drawnPoints)) return;

        _drawnPoints = points.ToList();
        await _chart.RenderAsync();
    }

    // Keep small changes visible by padding the displayed data range instead
    // of forcing every series through zero. The x-axis labels overlay the bottom
    // of the plot, so the scale reserves an empty band beneath the data for them.
    private void ApplyYScale()
    {
        var axis = _options?.Yaxis?.FirstOrDefault();
        if (axis is null || _plotted.Count == 0) return;

        var points = _plotted.Concat(Overlays.SelectMany(o => o.Data));
        var scale = ChartHelper.GetYScaleWithLabelGutter(
            (double)points.Min(p => p.Value), (double)points.Max(p => p.Value), ChartHelper.GetYTargetBands(Height));
        axis.Min = scale.Min;
        axis.Max = scale.Max;
        axis.TickAmount = scale.TickAmount;
        axis.ForceNiceScale = false;

        if (axis.Labels is YAxisLabels labels)
            labels.Formatter = points.Min(p => p.Value) >= 0m
                ? ChartHelper.GetNonNegativeYAxisTickFormatter(scale.Min, scale.Max, scale.TickAmount)
                : ChartHelper.GetYAxisTickFormatter(scale.Min, scale.Max, scale.TickAmount);
    }

    private string FormatMoney(decimal value) => MoneyFormatter.Format(value, CurrencyShortName);

    private void BuildOptions()
    {
        _builtForAccent = ChartAccent;
        _builtForCurrency = CurrencyShortName;

        _options = new ApexChartOptions<TimeSeriesModel>
        {
            Chart = new Chart
            {
                Toolbar = new Toolbar { Show = false },
                Zoom = new Zoom { Enabled = false },
                Background = "transparent",
                FontFamily = "Roboto, sans-serif",
                // The card paints saved data and then refreshes, so an entrance would replay on every visit.
                Animations = new Animations { Enabled = false },
            },
            Colors = [ChartAccent],
            Stroke = new Stroke { Curve = Curve.Stepline, Width = 2.5, LineCap = LineCap.Round },
            DataLabels = new DataLabels { Enabled = false },
            Legend = new Legend
            {
                Show = false,
                Position = LegendPosition.Top,
                HorizontalAlign = ApexCharts.Align.Left,
                ItemMargin = new LegendItemMargin { Horizontal = 8 },
                Markers = new LegendMarkers { OffsetX = -2 }
            },
            Fill = new Fill
            {
                Type = [FillType.Gradient],
                Gradient = new FillGradient
                {
                    ShadeIntensity = 1,
                    // 2-stop gradient (no intermediate stop): opacity always starts at
                    // 0.45 at the very top of the SVG and fades to 0 at the bottom.
                    // With 3 stops [0,62,100] the gradient reached 0 at 62% of chart
                    // height; when the line was high (right side of chart) the fill
                    // covered the full height but the visible band was already near-zero
                    // opacity – making the right side look empty. 2 stops keeps the
                    // gradient proportional to the fill area for any line position.
                    OpacityFrom = 0.45,
                    OpacityTo = 0d,
                    Stops = [0, 100],
                },
            },
            Markers = new Markers
            {
                // Size / StrokeWidth are set to 0.1 (non-zero so the serializer includes
                // them). 0.1 px is sub-pixel – invisible at rest. On hover ApexCharts
                // resizes to Hover.Size = 5 making the dot visible. The previous CSS
                // display:none approach also hid the hover dot.
                Size = 0.1,
                StrokeWidth = 0.1,
                Colors = [ChartAccent],
                StrokeColors = "#23232a",
                Hover = new MarkersHover { Size = 5 },
            },
            Grid = new Grid
            {
                // Theme-neutral grey: the app follows the system light/dark preference,
                // so gridlines/labels must read on both a light and a dark card surface.
                BorderColor = "rgba(128,128,128,0.18)",
                StrokeDashArray = 0,
                // Left = 6 keeps a series that starts on a tick off the tick label.
                Padding = new Padding { Left = 6, Right = 8, Top = 4, Bottom = 0 },
                Xaxis = new GridXAxis { Lines = new Lines { Show = false } },
                Yaxis = new GridYAxis { Lines = new Lines { Show = true } },
            },
            Xaxis = new XAxis
            {
                Type = XAxisType.Datetime,
                // No fixed TickAmount: let ApexCharts place datetime ticks on natural
                // boundaries. A fixed count lands ticks mid-month and repeats labels
                // (e.g. "Jan '26 Jan '26") when the series has fewer points than ticks.
                AxisBorder = new AxisBorder { Show = false },
                AxisTicks = new AxisTicks { Show = false },
                Crosshairs = new AxisCrosshairs { Show = true, Width = 1 },
                Labels = new XAxisLabels
                {
                    // The chart's inner div is pushed 30px below the card (see the
                    // .razor) so ApexCharts' reserved x-axis row is clipped and the
                    // gradient sits flush with the bottom border. The month labels live
                    // in that clipped row; OffsetY lifts them back up so they sit just
                    // inside the card's bottom edge (bottom-aligned). The chart SVG is
                    // rendered at 2x, so each unit of OffsetY shifts the label ~2px:
                    // -16 lands the labels ~6px above the card bottom. (0 dropped them
                    // below the clip; -34 floated them ~40px up into the plot.)
                    OffsetY = -16,
                    Style = new AxisLabelStyle { Colors = "rgba(130,130,130,0.95)", FontSize = "12px" },
                    // Format per tick granularity so sub-month ranges don't repeat the
                    // month (e.g. a "This month" daily range showed "Jun '26" on every tick,
                    // and finer-than-month ticks duplicated "Jan '26 Jan '26"). Day ticks now
                    // carry the day, month ticks the month+year, year ticks the year.
                    DatetimeFormatter = new DatetimeFormatter { Year = "yyyy", Month = "MMM 'yy", Day = "dd MMM" },
                },
            },
            Yaxis =
            [
                new YAxis
                {
                    // Min / Max / TickAmount are set per-series in ApplyYScale.
                    // Labels sit in a reserved left gutter (not floating over the plot), so
                    // the series line and fill never run through them. The grid's right
                    // padding keeps the line off the card's right edge. #936
                    AxisBorder = new AxisBorder { Show = false },
                    AxisTicks = new AxisTicks { Show = false },
                    Labels = new YAxisLabels
                    {
                        OffsetX = 0,
                        Style = new AxisLabelStyle { Colors = "rgba(130,130,130,0.95)", FontSize = "12px" },
                        // compact currency ticks: 2.5k / 7.5k / 10k / 13k
                        Formatter = ChartHelper.CompactCurrencyTickFormatter,
                    },
                },
            ],
            Tooltip = new Tooltip
            {
                Enabled = true,
                // Track the nearest point under the cursor. Intersect mode (ApexCharts' default
                // for a single series) only fires on the marker itself, and the markers are
                // 0.1px at rest, so hovering never showed a tooltip.
                Shared = true,
                Intersect = false,
                Theme = Mode.Dark,
                // Pin the tooltip to the plot's top-left corner. The card is
                // overflow:hidden (it clips the pushed-out x-axis label row), which
                // would also clip a cursor-following tooltip near the chart edges. A
                // fixed tooltip always renders inside the visible plot area while the
                // crosshair + marker dot still track the hovered point. Content stays
                // per-point: date title + formatted value.
                Fixed = new TooltipFixed { Enabled = true, Position = TooltipPosition.TopLeft, OffsetX = 8, OffsetY = 8 },
                // Points are daily, so the date names the day being inspected.
                X = new TooltipX { Format = "dd MMM yyyy" },
                Y = new TooltipY
                {
                    // Same shape as the header value (MoneyFormatter): "12,480.00 PLN".
                    Formatter = ChartHelper.GetCurrencyFormatter(CurrencyShortName),
                },
                Marker = new TooltipMarker { Show = true },
            },
        };
    }
}