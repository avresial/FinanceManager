using ApexCharts;
using Bunit;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Contracts.Dashboard;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Moq;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components;

public sealed class TransactionHoldingsValueChartTests : IAsyncDisposable
{
    private const string _renderChart = "blazor_apexchart.renderChart";
    private static readonly DateTime _start = new(2026, 9, 7, 0, 0, 0, DateTimeKind.Utc);
    private readonly BunitContext _context = new();
    // ApexCharts loads its script on the chart's first render; until the import completes the chart cannot be drawn.
    private readonly TaskCompletionSource<IJSObjectReference> _import = new();
    private readonly Mock<IJSObjectReference> _module = new();
    private readonly Mock<IJSObjectReference> _apexCharts = new();

    public TransactionHoldingsValueChartTests()
    {
        _module.Setup(m => m.InvokeAsync<IJSObjectReference>("get_apexcharts", It.IsAny<object?[]?>()))
            .ReturnsAsync(_apexCharts.Object);
        var runtime = new Mock<IJSRuntime>();
        runtime.Setup(r => r.InvokeAsync<IJSObjectReference>("import", It.IsAny<object?[]?>()))
            .Returns(() => new ValueTask<IJSObjectReference>(_import.Task));
        _context.Services.AddMudServices();
        _context.Services.AddSingleton(runtime.Object);
    }

    [Fact]
    public async Task NewDataWhileTheChartIsStillLoading_WaitsForTheChartToBeDrawn()
    {
        var cut = Render(Points(1_000m));

        cut.Render(p => p.Add(x => x.Series, Points(1_050m)));
        await SettleAsync(cut);
        Assert.Equal(0, DrawCount());

        await LoadAndMountAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal(2, DrawCount()));
    }

    [Fact]
    public async Task NewSeriesSet_LetsTheNewChartDrawItselfInsteadOfRedrawingIt()
    {
        var cut = Render(Points(null));
        await LoadAndMountAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal(1, DrawCount()));
        var chart = cut.FindComponent<ApexChart<HoldingsValuePointDto>>().Instance;

        cut.Render(p => p.Add(x => x.Series, Points(1_050m)));
        await SettleAsync(cut);

        Assert.NotSame(chart, cut.FindComponent<ApexChart<HoldingsValuePointDto>>().Instance);
        Assert.Equal(2, DrawCount());
    }

    [Fact]
    public async Task NewDataAfterTheChartIsDrawn_RedrawsIt()
    {
        var cut = Render(Points(1_000m));
        await LoadAndMountAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal(1, DrawCount()));

        cut.Render(p => p.Add(x => x.Series, Points(1_050m)));

        cut.WaitForAssertion(() => Assert.Equal(2, DrawCount()));
    }

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    private IRenderedComponent<TransactionHoldingsValueChart> Render(List<HoldingsValuePointDto> series) =>
        _context.Render<TransactionHoldingsValueChart>(p => p.Add(x => x.Series, series).Add(x => x.Currency, "USD")
            .Add(x => x.BenchmarkName, "Capital + inflation"));

    // bUnit has no ApexCharts script to report the chart as drawn, so the test raises that event itself.
    private async Task LoadAndMountAsync(IRenderedComponent<TransactionHoldingsValueChart> cut)
    {
        _import.TrySetResult(_module.Object);
        await SettleAsync(cut);
        var chart = cut.FindComponent<ApexChart<HoldingsValuePointDto>>();
        await cut.InvokeAsync(() => chart.Instance.OnMounted.InvokeAsync());
    }

    // Lets the yields inside ApexCharts' render path run before asserting that nothing was drawn.
    private static async Task SettleAsync(IRenderedComponent<TransactionHoldingsValueChart> cut)
    {
        for (var i = 0; i < 5; i++)
            await cut.InvokeAsync(Task.Yield);
    }

    private int DrawCount() => _apexCharts.Invocations.Count(invocation => invocation.Arguments.FirstOrDefault() is _renderChart);

    private static List<HoldingsValuePointDto> Points(decimal? benchmark) =>
        [new(_start, 1_000m, 1_000m, benchmark), new(_start.AddDays(1), 1_100m, 1_000m, benchmark)];
}