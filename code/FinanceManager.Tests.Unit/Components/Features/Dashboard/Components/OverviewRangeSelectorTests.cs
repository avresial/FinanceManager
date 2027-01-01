using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Components.Shared.Helpers;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components;

[Trait("Category", "Unit")]
public class OverviewRangeSelectorTests
{
    private static readonly string[] _ranges = ["Month", "1M", "3M", "6M", "YTD", "1Y"];

    private readonly List<(DateTime Start, DateTime End)> _changes = [];

    [Fact]
    public async Task OpensOnOneMonth_InALabelledGroupThatShowsTheDates()
    {
        await using var context = CreateContext();

        var cut = Render(context);

        Assert.Equal("Date range", cut.Find("[role=group]").GetAttribute("aria-label"));
        Assert.Equal("1M", Selected(cut));
        // bUnit reports a phone, which gets the short dates and month name.
        Assert.Equal("12 Sep – 12 Oct", cut.Find(".fm-range-header p").TextContent);
        Assert.Empty(cut.FindAll("h2"));
        Assert.Equal([DateTime.UtcNow.ToString("MMM", DateFormatter.Culture), .. _ranges[1..], ""],
            cut.FindAll("[role=group] button").Select(button => button.TextContent.Trim()));
        Assert.Empty(_changes);
    }

    [Theory]
    [InlineData("1M")]
    [InlineData("3M")]
    [InlineData("1Y")]
    public async Task Choice_IsSelectedAndReportsItsDates(string range)
    {
        await using var context = CreateContext();
        var cut = Render(context);

        await cut.FindAll("button").Single(button => button.TextContent.Trim() == range).ClickAsync(new());

        Assert.Equal(range, Selected(cut));
        var (start, end) = Assert.Single(_changes);
        Assert.Equal(DateRangeHelper.GetOverviewRange(range, end), (start, end));
    }

    [Fact]
    public async Task CustomDates_AreReportedOnce_AsWholeDaysInUtc()
    {
        await using var context = CreateContext();
        var cut = Render(context);
        var picked = cut.FindComponent<DateRangeSelector>().Instance.CustomDateRangeChanged;
        var range = new DateRange(new DateTime(2026, 2, 3), new DateTime(2026, 2, 9));

        await cut.InvokeAsync(() => picked.InvokeAsync(range));
        await cut.InvokeAsync(() => picked.InvokeAsync(new DateRange(range.Start, range.End)));
        await cut.InvokeAsync(() => picked.InvokeAsync(null));

        var (start, end) = Assert.Single(_changes);
        Assert.Equal((new DateTime(2026, 2, 3), new DateTime(2026, 2, 10).AddTicks(-1)), (start, end));
        Assert.Equal(DateTimeKind.Utc, start.Kind);
        Assert.Equal("Custom dates", cut.Find("[aria-pressed=true]").GetAttribute("aria-label"));
    }

    private static string Selected(IRenderedComponent<OverviewRangeSelector> cut) =>
        Assert.Single(cut.FindAll("[aria-pressed=true]")).TextContent.Trim();

    private IRenderedComponent<OverviewRangeSelector> Render(BunitContext context) =>
        context.Render<OverviewRangeSelector>(parameters => parameters
            .Add(selector => selector.Ranges, _ranges)
            .Add(selector => selector.Start, new DateTime(2026, 9, 12))
            .Add(selector => selector.End, new DateTime(2026, 10, 12))
            .Add(selector => selector.DateChanged, _changes.Add));

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        return context;
    }
}