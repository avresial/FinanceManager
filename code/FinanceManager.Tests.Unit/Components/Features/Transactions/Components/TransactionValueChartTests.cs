using Bunit;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components;

[Trait("Category", "Unit")]
public sealed class TransactionValueChartTests : BunitContext
{
    private static readonly DateTime _start = new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TransactionKindDto[] _all = [TransactionKindDto.Cash, TransactionKindDto.Bond, TransactionKindDto.Investment];

    public TransactionValueChartTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    [Fact]
    public async Task SelectedDay_MovesTheWholeHeader_AndLeavesThePlotAlone()
    {
        var cut = Render(Values(_all, Day(0, 10m, -5m, 20m, 30m), Day(1, 20m, -5m, 20m, 30m), Day(2, 100m, -40m, 20m, 30m)) with
        {
            ConvertedCurrencies = ["USD"],
        });
        Assert.Equal("110.00 PLN", Text(cut, "total"));
        Assert.Equal("+55.00 · +100.0% in range", Text(cut, "status"));
        Assert.Empty(cut.FindAll("[data-testid='transaction-values-status'] .mud-success-text"));
        Assert.Equal("USD converted to PLN", Text(cut, "converted"));
        var plot = cut.FindComponent<TransactionValuePlot>();
        var drawn = plot.RenderCount;

        await cut.InvokeAsync(() => cut.Instance.SelectDay(1));

        Assert.Equal("65.00 PLN", Text(cut, "total"));
        Assert.Equal("31 Dec 2026", Text(cut, "status"));
        Assert.Equal(["20.00", "-5.00", "20.00", "30.00"], cut.FindAll("[data-part] b").Select(part => part.TextContent));
        Assert.Single(cut.FindAll("[data-testid='transaction-values-day']"));
        Assert.Equal(drawn, plot.RenderCount);

        await cut.InvokeAsync(() => cut.Instance.SelectDay(null));
        Assert.Equal("110.00 PLN", Text(cut, "total"));
        Assert.Empty(cut.FindAll("[data-testid='transaction-values-day']"));
    }

    [Fact]
    public async Task ArrowKeys_ChangeWhatIsSpoken_AndThePointerDoesNot()
    {
        var cut = Render(Values(_all, Day(0, 10m, 0m, 20m, 30m), Day(1, 20m, 0m, 20m, 30m), Day(2, 30m, 0m, 20m, 30m)));
        string Spoken() => cut.Find("[role=slider]").GetAttribute("aria-valuetext")!;
        Assert.Equal("1 Jan 2027, 80.00 PLN, Cash 30.00, Bonds 20.00, Investments 30.00", Spoken());

        await cut.InvokeAsync(() => cut.Instance.SelectDay(0));
        Assert.StartsWith("1 Jan 2027", Spoken());

        await cut.InvokeAsync(() => cut.Instance.MoveDay("ArrowRight"));
        Assert.StartsWith("31 Dec 2026, 70.00 PLN", Spoken());
        Assert.Equal("2", cut.Find("[role=slider]").GetAttribute("aria-valuenow"));

        await cut.InvokeAsync(() => cut.Instance.MoveDay("Home"));
        await cut.InvokeAsync(() => cut.Instance.MoveDay("ArrowLeft"));
        Assert.StartsWith("30 Dec 2026", Spoken());

        await cut.InvokeAsync(() => cut.Instance.MoveDay("Escape"));
        Assert.StartsWith("1 Jan 2027", Spoken());
        Assert.Empty(cut.FindAll("[data-testid='transaction-values-day']"));
    }

    [Fact]
    public void OneType_ShowsGainAgainstCapitalInColour_WithCapitalAndBenchmark()
    {
        var cut = Render(Values([TransactionKindDto.Investment], Day(0, 0m, 0m, 0m, 90m) with { Capital = 100m, Benchmark = 101m }) with { BenchmarkName = "Capital + inflation" });

        Assert.Equal("-10.00 · -10.0% vs. capital", Text(cut, "status"));
        Assert.Single(cut.FindAll("[data-testid='transaction-values-status'] .mud-error-text"));
        Assert.Equal(["Capital100.00", "Capital + inflation101.00"], cut.FindAll(".fm-value-parts > div").Select(line => line.TextContent));
        Assert.Single(cut.FindAll("[data-testid='transaction-values-capital']"));
        Assert.Single(cut.FindAll("[data-testid='transaction-values-benchmark']"));
    }

    [Fact]
    public void MissingBenchmark_SaysWhy()
    {
        var cut = Render(Values([TransactionKindDto.Investment], Day(0, 0m, 0m, 0m, 90m) with { Capital = 100m }) with
        {
            BenchmarkName = "S&P 500",
            BenchmarkUnavailable = "No prices yet",
        });

        Assert.Contains("No prices yet", Text(cut, "benchmark-unavailable"));
    }

    [Fact]
    public void MissingRate_NamesTheCurrency_AndShowsNoAmountForWhatItHides()
    {
        var cut = Render(Values(_all, Day(0, 50m, null, 20m, null) with { IsPartial = true }) with { MissingCurrencies = ["USD"] });

        Assert.Equal("70.00 PLN", Text(cut, "total"));
        Assert.Equal("Without USD: no exchange rate", Text(cut, "status"));
        Assert.Equal(["50.00", "No rate", "20.00", "No rate"], cut.FindAll("[data-part] b").Select(part => part.TextContent));
        Assert.Contains("without cash owed, investments", cut.Find("[role=slider]").GetAttribute("aria-valuetext"));
    }

    [Fact]
    public async Task MissingPrice_MarksThePartialTotal_AlsoOnATouchedDay()
    {
        var cut = Render(Values(_all, Day(0, 50m, 0m, 20m, null) with { IsPartial = true }) with { MissingHoldings = [new(TransactionKindDto.Investment, "CSPX")] });

        Assert.Equal("Without investments: CSPX has no price", Text(cut, "status"));
        Assert.Equal("No price", cut.Find("[data-part='Investments'] b").TextContent);
        await cut.InvokeAsync(() => cut.Instance.SelectDay(0));
        Assert.Equal("30 Dec 2026 · without investments", Text(cut, "status"));
    }

    [Fact]
    public void GapOnEarlierDaysOnly_ReplacesTheChange_ThatWouldBeWrong()
    {
        var cut = Render(Values(_all, Day(0, 50m, 0m, 20m, null) with { IsPartial = true }, Day(1, 50m, 0m, 20m, 30m)) with { MissingHoldings = [new(TransactionKindDto.Investment, "CSPX")] });

        Assert.Equal("100.00 PLN", Text(cut, "total"));
        Assert.Equal("Earlier days without CSPX", Text(cut, "status"));
    }

    [Fact]
    public void NothingKnown_ShowsNoAmountInsteadOfZero()
    {
        var cut = Render(Values([TransactionKindDto.Bond], Day(0, 0m, 0m, null, 0m) with { IsPartial = true }) with { MissingHoldings = [new(TransactionKindDto.Bond, "EDO1235")] });

        Assert.Equal("No value yet", Text(cut, "total"));
        Assert.Equal("Without EDO1235: no price", Text(cut, "status"));
    }

    [Fact]
    public void ChangeFromNextToNothing_HasNoPercentage()
    {
        var values = Values(_all, Day(0, 500m, 0m, 20m, 30m)) with { Opening = Day(-1, 1m, 0m, 0m, 0m) };

        Assert.Equal("+549.00 in range", Text(Render(values), "status"));
    }

    private IRenderedComponent<TransactionValueChart> Render(TransactionDailyValuesDto values) =>
        Render<TransactionValueChart>(parameters => parameters.Add(p => p.Model, new TransactionValueChartModel(values, isMobile: false)));

    private static string Text(IRenderedComponent<TransactionValueChart> cut, string testId) =>
        string.Join(' ', cut.Find($"[data-testid='transaction-values-{testId}']").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static TransactionDailyValuesDto Values(TransactionKindDto[] kinds, params TransactionDailyValuePointDto[] points) =>
        new("PLN", [], [.. kinds], Day(-1, 5m, 0m, 20m, 30m), [.. points]);

    private static TransactionDailyValuePointDto Day(int day, decimal? cash, decimal? owed, decimal? bonds, decimal? investments) =>
        new(_start.AddDays(day), cash, owed, bonds, investments);
}