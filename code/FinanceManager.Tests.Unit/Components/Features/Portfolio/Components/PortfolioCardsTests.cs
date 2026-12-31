using Bunit;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Portfolio.Components;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Portfolio.Models;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Shared.Components.Charts;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Assets;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Tests.Unit.Components.Features.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Portfolio.Components;

[Trait("Category", "Unit")]
public class PortfolioCardsTests
{
    private static readonly DateTime _end = new(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);
    private readonly Mock<ISnapshotService> _snapshots = new();

    private static readonly PortfolioPricesDto _portfolio = new("PLN",
    [
        new("listing-1", "Fund", "ETF", "ABC", 2, 200, 220, [90, null, 110], null),
        new("bond-1", "Savings", "Bond", null, 1, 100, 95, [100, 95], null),
        new("listing-2", "Unconverted", "Stock", "XYZ", 1, 50, null, [null], "No exchange rate")
    ], 0);

    [Fact]
    public async Task Holdings_CompareOnlyPricedRows_AndLeaveGaps()
    {
        using var handler = new RecordingHttpHandler(_ => Json(_portfolio));
        await using var context = CreateContext(handler);
        var cut = context.Render<InvestmentHoldingsCardContainer>(p => p.Add(c => c.AsOf, _end));
        Assert.Contains("1 of 2 above cost", cut.Markup);
        Assert.Contains("Unconverted left out", cut.Markup);
        Assert.Equal("+10%", cut.Find("strong.gain").TextContent);
        Assert.Equal("-5%", cut.Find("strong.loss").TextContent);
        Assert.Equal(2, cut.Find("path.gain").GetAttribute("d")!.Count(c => c == 'M'));
        // Cost 100 between 90 and 110 is the middle of the chart. The split is in chart units, each path naming its own clip.
        Assert.Equal("20", cut.Find("line").GetAttribute("y1"));
        Assert.Equal("21", cut.Find("[id='gain-listing-1'] rect").GetAttribute("height"));
        Assert.Equal("21", cut.Find("[id='loss-listing-1'] rect").GetAttribute("y"));
        Assert.Equal(["url(#gain-listing-1)", "url(#gain-bond-1)", "url(#gain-listing-2)"], cut.FindAll("path.gain").Select(p => p.GetAttribute("clip-path")));
        await cut.InvokeAsync(() => cut.FindAll("button.holding")[1].Click());
        Assert.Contains("Face value 100.00 PLN", cut.Find(".detail").TextContent);
        Assert.Contains("95.00 PLN", cut.Find(".detail").TextContent);
        Assert.Equal(3, cut.FindAll(".holding").Count);
        _snapshots.Verify(s => s.SetAsync($"investment-holdings:v4:-7:{DefaultCurrency.PLN.Id}",
            It.Is<PortfolioCardSnapshot<PortfolioPricesDto>>(v => v.End == _end)), Times.Once);
    }

    [Fact]
    public async Task Holdings_RetryAndStaleRefresh_NeverSaveErrors()
    {
        var fail = true;
        using var handler = new RecordingHttpHandler(_ => fail ? new(HttpStatusCode.ServiceUnavailable) : Json(_portfolio));
        await using var context = CreateContext(handler);
        var cut = context.Render<InvestmentHoldingsCardContainer>(p => p.Add(c => c.AsOf, _end));
        Assert.Contains("Try again", cut.Find(".mud-alert").TextContent);
        fail = false;
        await cut.InvokeAsync(() => cut.Find(".mud-alert button").Click());
        Assert.Empty(cut.FindAll(".mud-alert"));
        fail = true;
        cut.Render(p => p.Add(c => c.AsOf, _end));
        Assert.Contains("Couldn't refresh holdings.", cut.Find(".mud-alert").TextContent);
        Assert.Equal(3, cut.FindAll(".holding").Count);
        _snapshots.Verify(s => s.SetAsync(It.IsAny<string>(), It.IsAny<PortfolioCardSnapshot<PortfolioPricesDto>>()), Times.Once);
    }

    [Fact]
    public async Task Value_AfterAFullExit_HidesTheGainChipAndSaysThereAreNoOpenPositions()
    {
        using var handler = new RecordingHttpHandler(r => r.RequestUri!.AbsolutePath switch
        {
            var path when path.Contains("/GetInvestmentGainLoss/") => new(HttpStatusCode.NoContent),
            var path when path.EndsWith("/holdings") => Json(new InvestmentHoldingDto[] { new(3, "SOLD", "Berlin", AssetTypeDto.ETF, 0, "EUR", 50m) }),
            var path when path.Contains("/BenchmarkSeries/") => Json(InvestmentBenchmarkSeries.Empty),
            var path when path.Contains("/ValueSeries/") => Json(new Dictionary<DateTime, decimal> { [_end.AddDays(-3)] = 100, [_end] = 0 }),
            _ => Json(new Dictionary<DateTime, decimal>())
        });
        await using var context = CreateContext(handler);

        var cut = context.Render<InvestmentsValueCardContainer>(p => p.Add(c => c.StartDateTime, _end.AddDays(-30)).Add(c => c.EndDateTime, _end));

        var chart = cut.FindComponent<TimeSeriesValueCard>().Instance;
        Assert.Null(chart.DeltaBaseline);
        Assert.Empty(cut.FindAll(".fm-tsvc-delta"));
        Assert.Equal("No open positions", chart.SummaryCaption);
        Assert.Equal("PLN", chart.CurrencyShortName);
    }

    [Fact]
    public async Task Value_RetriesFailedSeries_AndRefreshesOwnerChartUnderStableKey()
    {
        bool fail = true;
        using var handler = new RecordingHttpHandler(r => r.RequestUri!.AbsolutePath switch
        {
            var path when path.Contains("/GetInvestmentGainLoss/") => Json(new UnrealizedGainLossResult("Investments", 100, 125, 25, 25, _end, 0)),
            var path when path.EndsWith("/holdings") => Json(new InvestmentHoldingDto[] { new(2, "FUND", "Berlin", AssetTypeDto.ETF, 3, "EUR", 20m) }),
            var path when path.Contains("/CapitalSeries/") => Json(new Dictionary<DateTime, decimal> { [_end.AddDays(-2)] = 100 }),
            var path when path.Contains("/BenchmarkSeries/") => Json(new InvestmentBenchmarkSeries(new Dictionary<DateTime, decimal> { [_end] = 110 })),
            var path when path.Contains("/ValueSeries/") => fail ? new(HttpStatusCode.ServiceUnavailable) :
                Json(new Dictionary<DateTime, decimal> { [_end.AddDays(-3)] = 0, [_end] = 125 }),
            _ => throw new InvalidOperationException(r.RequestUri.AbsolutePath)
        });
        await using var context = CreateContext(handler);
        var refresh = new List<bool>();
        var cut = context.Render<InvestmentsValueCardContainer>(p => p.Add(c => c.StartDateTime, _end.AddDays(-30))
            .Add(c => c.EndDateTime, _end).Add(c => c.RefreshingChanged, (bool v) => refresh.Add(v)));
        Assert.True(cut.FindComponent<TimeSeriesValueCard>().Instance.HasError);
        fail = false;
        await cut.InvokeAsync(() => cut.FindComponent<TimeSeriesValueCard>().Instance.OnRetry.InvokeAsync());
        var chart = cut.FindComponent<TimeSeriesValueCard>().Instance;
        Assert.False(chart.HasError);
        Assert.Equal(125, Assert.Single(chart.Data).Value);
        Assert.Equal(100m, chart.DeltaBaseline);
        Assert.Equal(["Capital", "Capital + inflation"], chart.Overlays.Select(o => o.Name));
        Assert.Equal(_end, chart.Overlays[0].Data[^1].DateTime);
        cut.Render(p => p.Add(c => c.StartDateTime, _end.AddDays(-7)));
        Assert.Equal(15, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.DoesNotContain("account", r.PathAndQuery, StringComparison.OrdinalIgnoreCase));
        Assert.Equal([true, false, true, false, true, false], refresh);
        _snapshots.Verify(s => s.SetAsync($"investments-value:v4:-7:{DefaultCurrency.PLN.Id}:inflation",
            It.Is<PortfolioCardSnapshot<InvestmentsValueModel>>(v => v.Start == _end.AddDays(-7))), Times.Once);
    }

    [Fact]
    public async Task Value_WithAnUnpricedHolding_ShowsRemainingCostAndMarksTheEstimate()
    {
        // An unquoted holding contributes its remaining cost to both sides of the comparison.
        var cut = RenderValue(new UnrealizedGainLossResult("Investments", 100, 100, 0, 0, _end, 0) { UnpricedInstrumentsCount = 1 },
            new InvestmentHoldingDto(2, "FUND", "Berlin", AssetTypeDto.ETF, 3, "EUR", 0m), out var context);
        await using var _ = context;

        var chart = cut.FindComponent<TimeSeriesValueCard>().Instance;
        Assert.Equal("Cost basis 100.00 PLN", chart.SummaryCaption);
        Assert.Equal(100m, chart.SummaryValue);
        Assert.Equal(100m, chart.DeltaBaseline);
        Assert.Contains("Not priced · 1", cut.Markup);
    }

    [Fact]
    public async Task Value_WithAnFxExcludedHolding_KeepsTheChipForThePricedOnesAndNamesTheExcludedCount()
    {
        var cut = RenderValue(new UnrealizedGainLossResult("Investments", 100, 125, 25, 25, _end, 1),
            new InvestmentHoldingDto(2, "FUND", "Berlin", AssetTypeDto.ETF, 3, "EUR", 20m), out var context,
            new InvestmentHoldingDto(4, "NOFX", "Tokyo", AssetTypeDto.Stock, 5, "JPY", 9m));
        await using var _ = context;

        var chart = cut.FindComponent<TimeSeriesValueCard>().Instance;
        Assert.Equal("Cost basis 100.00 PLN", chart.SummaryCaption);
        Assert.DoesNotContain("Not priced", cut.Markup);
        Assert.Contains("Not converted · 1 excluded from totals", cut.Markup);
        Assert.Equal(100m, chart.DeltaBaseline);
    }

    [Fact]
    public async Task Value_WithAnUnquotedHoldingWhoseCostCannotBeConverted_SaysItIsExcludedNotValuedAtCost()
    {
        // No quote and no exchange rate for the purchase: the holding is left out of the totals, so nothing may claim a cost-based value.
        var cut = RenderValue(new UnrealizedGainLossResult("Investments", 100, 125, 25, 25, _end, 1, 0),
            new InvestmentHoldingDto(2, "FUND", "Berlin", AssetTypeDto.ETF, 3, "EUR", 20m), out var context,
            new InvestmentHoldingDto(4, "NOFX", "Tokyo", AssetTypeDto.Stock, 5, "JPY", 9m));
        await using var _ = context;

        Assert.DoesNotContain("Not priced", cut.Markup);
        Assert.DoesNotContain("purchase cost", cut.Markup);
        Assert.Contains("Not converted · 1 excluded from totals, exchange rate missing", cut.Markup);
    }

    [Fact]
    public async Task Value_WhenTheBenchmarkIsUnavailable_DrawsNoLineAndSaysWhy()
    {
        var cut = RenderValue(new UnrealizedGainLossResult("Investments", 100, 125, 25, 25, _end, 0),
            new InvestmentHoldingDto(2, "FUND", "Berlin", AssetTypeDto.ETF, 3, "EUR", 20m), InvestmentBenchmarkSeries.Unavailable("Too short."), out var context);
        await using var _ = context;

        Assert.Equal(["Capital"], cut.FindComponent<TimeSeriesValueCard>().Instance.Overlays.Select(o => o.Name));
        Assert.Equal("Too short.", cut.Find("[data-testid='overlay-note']").TextContent);
    }

    [Fact]
    public async Task Value_WithAnOversoldPosition_ShowsUnavailableCost()
    {
        // Oversold units are listed by Holdings but have no cost basis, so the server returns no gain/loss row.
        InvestmentHoldingDto oversold = new(1, "SHORT", "London", AssetTypeDto.Stock, -2, "GBP", 10m);
        var cut = RenderValue(null, oversold, out var context);
        await using var _ = context;

        var chart = cut.FindComponent<TimeSeriesValueCard>().Instance;
        Assert.Equal("Cost basis unavailable", chart.SummaryCaption);
        Assert.Null(chart.DeltaBaseline);
    }

    [Fact]
    public async Task Holdings_WhenEmpty_ShowsOneEmptyMessage()
    {
        using var handler = new RecordingHttpHandler(_ => Json(new PortfolioPricesDto("PLN", [], 0)));
        await using var context = CreateContext(handler);

        var cut = context.Render<InvestmentHoldingsCardContainer>(p => p.Add(c => c.AsOf, _end));

        Assert.Contains("No open holdings.", cut.Markup);
        Assert.DoesNotContain("No open positions", cut.Markup);
        Assert.Empty(cut.FindAll(".fm-card-header-subtitle"));
    }

    private IRenderedComponent<InvestmentsValueCardContainer> RenderValue(UnrealizedGainLossResult? gain,
        InvestmentHoldingDto holding, out BunitContext context, params InvestmentHoldingDto[] more)
    {
        return RenderValue(gain, holding, benchmark: null, out context, more);
    }

    private IRenderedComponent<InvestmentsValueCardContainer> RenderValue(UnrealizedGainLossResult? gain,
        InvestmentHoldingDto holding, InvestmentBenchmarkSeries? benchmark, out BunitContext context, params InvestmentHoldingDto[] more)
    {
        InvestmentHoldingDto[] rows = [holding, .. more];
        var handler = new RecordingHttpHandler(r => r.RequestUri!.AbsolutePath switch
        {
            var path when path.Contains("/GetInvestmentGainLoss/") => gain is null ? new(HttpStatusCode.NoContent) : Json(gain),
            var path when path.EndsWith("/holdings") => Json(rows),
            var path when path.Contains("/BenchmarkSeries/") => Json(benchmark ?? InvestmentBenchmarkSeries.Empty),
            var path when path.Contains("/ValueSeries/") => Json(new Dictionary<DateTime, decimal> { [_end.AddDays(-3)] = 100, [_end] = 125 }),
            _ => Json(new Dictionary<DateTime, decimal>())
        });
        context = CreateContext(handler);
        return context.Render<InvestmentsValueCardContainer>(p => p.Add(c => c.StartDateTime, _end.AddDays(-30)).Add(c => c.EndDateTime, _end));
    }

    private BunitContext CreateContext(RecordingHttpHandler handler)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddLogging();
        var login = new Mock<ILoginService>();
        login.Setup(s => s.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = -7, UserName = "guest", Password = "", UserRole = UserRole.User });
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(new SnapshotRefreshCoordinator(_snapshots.Object, NullLogger<SnapshotRefreshCoordinator>.Instance));
        var http = handler.CreateClient();
        var settings = new UserSettingsService(login.Object, Mock.Of<IUserService>(), new CurrencyHttpClient(http), new InstrumentSearchHttpClient(http), NullLogger<UserSettingsService>.Instance);
        settings.SetCurrency(DefaultCurrency.PLN);
        settings.SetBenchmark(null);
        context.Services.AddSingleton(settings);
        context.Services.AddSingleton<ISettingsService>(settings);
        context.Services.AddSingleton(new AssetsHttpClient(http));
        context.Services.AddSingleton(new InvestmentValuationHttpClient(http));
        context.Services.AddSingleton(new InvestmentTradesHttpClient(http));
        return context;
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}