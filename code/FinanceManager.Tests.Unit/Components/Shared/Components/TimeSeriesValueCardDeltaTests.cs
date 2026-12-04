using ApexCharts;
using Bunit;
using FinanceManager.Components.Shared.Components.Charts;
using FinanceManager.Domain.MoneyFlow.Entities;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Shared.Components;

[Trait("Category", "Unit")]
public class TimeSeriesValueCardDeltaTests
{
    private const string _green = "fm-tsvc-delta--good";
    private const string _red = "fm-tsvc-delta--bad";
    private static readonly DateTime _start = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Debt_Decreasing_ShowsDownArrowOnDebtAmountInGreen()
    {
        // -22,000 -> -21,600: the balance rose, but the debt fell by 400.
        await using var context = CreateContext();

        var cut = RenderCard(context, isDebt: true, -22_000m, -21_600m);

        var delta = cut.Find(".fm-tsvc-delta");
        Assert.Equal("Debt ▼ 400.00 PLN", delta.TextContent);
        Assert.Contains(_green, delta.ClassName);
    }

    [Fact]
    public async Task Debt_Increasing_ShowsUpArrowOnDebtAmountInRed()
    {
        await using var context = CreateContext();

        var cut = RenderCard(context, isDebt: true, -22_000m, -22_500m);

        var delta = cut.Find(".fm-tsvc-delta");
        Assert.Equal("Debt ▲ 500.00 PLN", delta.TextContent);
        Assert.Contains(_red, delta.ClassName);
    }

    [Fact]
    public async Task Debt_Unchanged_ShowsNeutralWordingInGreen()
    {
        await using var context = CreateContext();

        var cut = RenderCard(context, isDebt: true, -22_000m, -22_000m);

        var delta = cut.Find(".fm-tsvc-delta");
        Assert.Equal("Debt unchanged", delta.TextContent);
        Assert.Contains(_green, delta.ClassName);
    }

    [Fact]
    public async Task NonDebt_KeepsPercentageBadge()
    {
        await using var context = CreateContext();

        var cut = RenderCard(context, isDebt: false, 1_000m, 1_100m);

        var delta = cut.Find(".fm-tsvc-delta");
        Assert.Equal("▲ +10.0 %", delta.TextContent);
        Assert.Contains(_green, delta.ClassName);
    }

    [Fact]
    public async Task Debt_FromZero_ShowsUpArrowOnDebtAmountInRed()
    {
        await using var context = CreateContext();
        var cut = RenderCard(context, isDebt: true, 0m, -500m);
        var delta = cut.Find(".fm-tsvc-delta");
        Assert.Equal("Debt ▲ 500.00 PLN", delta.TextContent);
        Assert.Contains(_red, delta.ClassName);
    }

    [Fact]
    public async Task Debt_HeaderShowsThePositiveMagnitude_LikeTheDistributionCard()
    {
        await using var context = CreateContext();

        var cut = RenderCard(context, isDebt: true, -22_000m, -21_600m);

        Assert.Equal("21,600.00 PLN", cut.Find(".fm-tsvc-value").TextContent.Replace("\u00A0", " "));
    }

    [Fact]
    public async Task Debt_ChartSeries_SharesThePositiveSignOfTheHeadline()
    {
        await using var context = CreateContext();

        var cut = RenderCard(context, isDebt: true, -22_000m, -21_600m);

        var series = cut.FindComponent<ApexPointSeries<TimeSeriesModel>>().Instance.Items.ToList();
        Assert.Equal([22_000m, 21_600m], series.Select(point => point.Value));
        Assert.Equal("21,600.00 PLN", cut.Find(".fm-tsvc-value").TextContent.Replace("\u00A0", " "));
    }

    [Fact]
    public async Task NonDebt_ChartSeries_IsPlottedAsGiven()
    {
        await using var context = CreateContext();

        var cut = RenderCard(context, isDebt: false, -1_000m, -500m);

        var series = cut.FindComponent<ApexPointSeries<TimeSeriesModel>>().Instance.Items.ToList();
        Assert.Equal([-1_000m, -500m], series.Select(point => point.Value));
    }

    [Fact]
    public async Task NonDebt_FromZero_HidesUndefinedPercentageBadge()
    {
        await using var context = CreateContext();
        var cut = RenderCard(context, isDebt: false, 0m, 500m);
        Assert.Empty(cut.FindAll(".fm-tsvc-delta"));
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        return context;
    }

    private static IRenderedComponent<TimeSeriesValueCard> RenderCard(
        BunitContext context, bool isDebt, decimal first, decimal last) =>
        context.Render<TimeSeriesValueCard>(parameters => parameters
            .Add(card => card.Title, "Liabilities value over time")
            .Add(card => card.IsDebt, isDebt)
            .Add(card => card.Data, [new TimeSeriesModel(_start, first), new TimeSeriesModel(_start.AddMonths(1), last)]));
}