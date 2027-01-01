using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards;

[Trait("Category", "Unit")]
public class MonthBarsTests
{
    [Theory]
    [InlineData(0, 0, "100%", "height:0%")] // Nothing to draw: zero stays at the bottom.
    [InlineData(10, 30, "100%", "height:33.3333%")]
    [InlineData(10, -10, "50%", "height:50%")]
    [InlineData(25, 900, "100%", "height:50%")] // Capped at the maximum of 50.
    public async Task ScalesBarsAroundZero(int first, int second, string zero, string firstHeight)
    {
        await using var context = new BunitContext();

        var bars = context.Render<MonthBars>(parameters => parameters
            .Add(x => x.FirstMonth, new DateOnly(2026, 1, 1))
            .Add(x => x.Values, [first, second])
            .Add(x => x.Maximum, 50)
            .Add(x => x.Caption, value => value.ToString("0"))
            .Add(x => x.Describe, index => $"month {index}"));

        Assert.Equal($"--zero:{zero}", bars.Find(".chart").GetAttribute("style"));
        Assert.Equal(firstHeight, bars.Find(".bar").GetAttribute("style"));
        Assert.Equal("February 2026 so far: month 1", bars.FindAll(".month")[1].GetAttribute("aria-label"));
    }
}