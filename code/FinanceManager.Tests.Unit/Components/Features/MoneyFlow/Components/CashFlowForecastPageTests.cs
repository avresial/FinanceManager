using Bunit;
using FinanceManager.Components.Features.MoneyFlow.Components;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.MoneyFlow.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.MoneyFlow.Components;

[Trait("Category", "Unit")]
public class CashFlowForecastPageTests
{
    private const string _key = "cash-flow-forecast-page:7:0:90";

    [Fact]
    public async Task SnapshotHit_PaintsFullForecastBeforeFetching_AndUnchangedRefreshDoesNotWrite()
    {
        var snapshots = Snapshots(Forecast("CACHED", 90));
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);

        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("CACHED", cut.Markup);
            Assert.Contains("Salary", cut.Markup);
            Assert.Contains("+100.00", cut.Markup);
            Assert.DoesNotContain("Loading the forecast", cut.Markup);
        });

        var renderCount = cut.RenderCount;
        handler.Complete(Forecast("CACHED", 90));
        cut.WaitForState(() => cut.RenderCount > renderCount);
        snapshots.Verify(service => service.SetAsync(It.IsAny<string>(), It.IsAny<CashFlowForecastPageSnapshot>()), Times.Never);
    }

    [Fact]
    public async Task SkippedCurrencies_AreNamed()
    {
        var forecast = Forecast("CACHED", 90);
        forecast.SkippedCurrencies = ["EUR"];
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, Snapshots(Forecast("CACHED", 90)));
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        Assert.Empty(cut.FindAll("[data-testid='skipped-currencies']"));

        handler.Complete(forecast);

        cut.WaitForAssertion(() => Assert.Equal(
            "Skipped EUR · No exchange rate", cut.Find("[data-testid='skipped-currencies']").TextContent.Trim()));
    }

    [Fact]
    public async Task SnapshotMiss_ShowsSkeletonThenPersistsCompleteForecast()
    {
        var snapshots = new Mock<ISnapshotService>();
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);

        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        Assert.Contains("Loading the forecast", cut.Markup);

        handler.Complete(Forecast("FRESH", 90));
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("FRESH", cut.Markup);
            Assert.DoesNotContain("Loading the forecast", cut.Markup);
            snapshots.Verify(service => service.SetAsync(_key, It.Is<CashFlowForecastPageSnapshot>(snapshot =>
                snapshot.UserId == 7 && snapshot.CurrencyId == 0 && snapshot.HorizonDays == 90
                && snapshot.Model != null && snapshot.Model.Currency == "PLN"
                && snapshot.Model.Forecast.Currency == "FRESH"
                && snapshot.Model.Forecast.AsOfDate == new DateTime(2026, 9, 16)
                && snapshot.Model.Forecast.HistoricalSeries.Count == 1
                && snapshot.Model.Forecast.ForecastSeries.Count == 2
                && snapshot.Model.Forecast.ExpectedTransactions.Count == 1)), Times.Once);
        });
    }

    [Theory]
    [InlineData(8, 0, 90, 90)]
    [InlineData(7, 1, 90, 90)]
    [InlineData(7, 0, 30, 30)]
    [InlineData(7, 0, 90, 30)]
    public async Task MismatchedSnapshot_IsNotPainted(int userId, int currencyId, int horizonDays, int forecastHorizon)
    {
        var snapshot = Snapshot(Forecast("WRONG", forecastHorizon));
        snapshot.UserId = userId;
        snapshot.CurrencyId = currencyId;
        snapshot.HorizonDays = horizonDays;
        var snapshots = new Mock<ISnapshotService>();
        snapshots.Setup(service => service.GetAsync<CashFlowForecastPageSnapshot>(_key)).ReturnsAsync(snapshot);
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);

        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        Assert.DoesNotContain("WRONG", cut.Markup);
        Assert.Contains("Loading the forecast", cut.Markup);
        handler.Complete(Forecast("FRESH", 90));
        cut.WaitForAssertion(() => Assert.Contains("FRESH", cut.Markup));
    }

    [Fact]
    public async Task ChangedRefresh_ReplacesPaintedForecastAndSnapshot()
    {
        var snapshots = Snapshots(Forecast("CACHED", 90));
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);

        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        Assert.Contains("CACHED", cut.Markup);

        var fresh = Forecast("FRESH", 90);
        fresh.ExpectedTransactions[0].Description = "Updated salary";
        handler.Complete(fresh);
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("FRESH", cut.Markup);
            Assert.Contains("Updated salary", cut.Markup);
            Assert.DoesNotContain("CACHED", cut.Markup);
            snapshots.Verify(service => service.SetAsync(_key, It.Is<CashFlowForecastPageSnapshot>(snapshot =>
                snapshot.Model != null && snapshot.Model.Forecast.Currency == "FRESH")), Times.Once);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshFailure_KeepsSnapshotAndShowsRefreshError_ThenRetryRecovers(bool emptyResponse)
    {
        var snapshots = Snapshots(Forecast("CACHED", 90));
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);

        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        if (emptyResponse) handler.Empty(90);
        else handler.Fail(90);
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("CACHED", cut.Markup);
            Assert.Contains("Salary", cut.Markup);
            Assert.Contains("Couldn't refresh", cut.Markup);
            Assert.DoesNotContain("Loading the forecast", cut.Markup);
        });
        snapshots.Verify(service => service.SetAsync(It.IsAny<string>(), It.IsAny<CashFlowForecastPageSnapshot>()), Times.Never);

        handler.Reset(90);
        snapshots.Setup(service => service.GetAsync<CashFlowForecastPageSnapshot>(_key))
            .ReturnsAsync((CashFlowForecastPageSnapshot?)null);
        var retry = cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Contains("Retry", StringComparison.Ordinal)).ClickAsync(new()));
        await handler.Started(90);
        Assert.Contains("CACHED", cut.Markup);
        Assert.DoesNotContain("Loading the forecast", cut.Markup);
        handler.Complete(Forecast("RECOVERED", 90));
        await retry;
        Assert.Contains("RECOVERED", cut.Markup);
        Assert.DoesNotContain("Couldn't refresh", cut.Markup);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task IncompleteSnapshot_FallsBackToFreshForecast(int missingField)
    {
        var forecast = Forecast("INCOMPLETE", 90);
        var snapshot = Snapshot(forecast);
        if (missingField == 0) snapshot.Model = null;
        else if (missingField == 1) snapshot.Model = new CashFlowForecastPageModel(null!, "PLN");
        else forecast.ForecastSeries = null!;
        var snapshots = new Mock<ISnapshotService>();
        snapshots.Setup(service => service.GetAsync<CashFlowForecastPageSnapshot>(_key)).ReturnsAsync(snapshot);
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        Assert.Contains("Loading the forecast", cut.Markup);
        Assert.DoesNotContain("INCOMPLETE", cut.Markup);
        handler.Complete(Forecast("FRESH", 90));
        cut.WaitForAssertion(() => Assert.Contains("FRESH", cut.Markup));
    }

    [Fact]
    public async Task SupersededFreshResponse_CannotRepaintOrWritePreviousHorizon()
    {
        var snapshots = Snapshots(Forecast("INITIAL", 90));
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        handler.Complete(Forecast("INITIAL", 90));

        var staleSelection = ClickHorizon(context, 60);
        await handler.Started(60);
        var latestSelection = ClickHorizon(context, 30);
        await handler.Started(30);
        handler.Complete(Forecast("LATEST", 30));
        await latestSelection;

        handler.Complete(Forecast("STALE", 60));
        await staleSelection;
        Assert.Contains("LATEST", cut.Markup);
        Assert.DoesNotContain("STALE", cut.Markup);
        Assert.DoesNotContain("Couldn", cut.Markup);
        snapshots.Verify(service => service.SetAsync("cash-flow-forecast-page:7:0:60", It.IsAny<CashFlowForecastPageSnapshot>()), Times.Never);
    }

    [Fact]
    public async Task FailureWithoutSnapshot_ShowsBlockingError()
    {
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler);
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        handler.Fail(90);

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Couldn't load the forecast", cut.Find("[data-testid='forecast-error'] h2").TextContent);
            Assert.DoesNotContain("Loading the forecast", cut.Markup);
            Assert.Empty(cut.FindAll("[data-testid='forecast-balance']"));
        });
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    public async Task SelectingHorizon_PaintsMatchingSnapshotThenRefreshes(int horizonDays)
    {
        var snapshots = Snapshots(Forecast("INITIAL", 90));
        var key = $"cash-flow-forecast-page:7:0:{horizonDays}";
        snapshots.Setup(service => service.GetAsync<CashFlowForecastPageSnapshot>(key))
            .ReturnsAsync(Snapshot(Forecast("MATCHING", horizonDays)));
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        handler.Complete(Forecast("INITIAL", 90));
        cut.WaitForState(() => cut.RenderCount >= 3);

        var selection = ClickHorizon(context, horizonDays);
        await handler.Started(horizonDays);
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("MATCHING", cut.Markup);
            Assert.DoesNotContain("INITIAL", cut.Markup);
            Assert.DoesNotContain("Loading the forecast", cut.Markup);
        });

        handler.Complete(Forecast("REFRESHED", horizonDays));
        await selection;
        Assert.Contains("REFRESHED", cut.Markup);
        snapshots.Verify(service => service.SetAsync(key, It.Is<CashFlowForecastPageSnapshot>(snapshot =>
            snapshot.HorizonDays == horizonDays && snapshot.Model != null
            && snapshot.Model.Forecast.HorizonDays == horizonDays)), Times.Once);
    }

    [Fact]
    public async Task SelectingHorizonWithoutSnapshot_HidesPreviousForecastUntilFreshDataArrives()
    {
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, Snapshots(Forecast("INITIAL", 90)));
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        handler.Complete(Forecast("INITIAL", 90));

        var selection = ClickHorizon(context, 30);
        await handler.Started(30);
        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("INITIAL", cut.Markup);
            Assert.Contains("Loading the forecast", cut.Markup);
        });
        handler.Complete(Forecast("LATEST", 30));
        await selection;
        Assert.Contains("LATEST", cut.Markup);
    }

    [Fact]
    public async Task SupersededSnapshotRead_CannotPaintOrFetchPreviousHorizon()
    {
        var snapshots = Snapshots(Forecast("INITIAL", 90));
        var staleRead = new TaskCompletionSource<CashFlowForecastPageSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        snapshots.Setup(service => service.GetAsync<CashFlowForecastPageSnapshot>("cash-flow-forecast-page:7:0:60"))
            .Returns(staleRead.Task);
        snapshots.Setup(service => service.GetAsync<CashFlowForecastPageSnapshot>("cash-flow-forecast-page:7:0:30"))
            .ReturnsAsync(Snapshot(Forecast("LATEST", 30)));
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        handler.Complete(Forecast("INITIAL", 90));

        var staleSelection = ClickHorizon(context, 60);
        cut.WaitForAssertion(() => snapshots.Verify(service => service.GetAsync<CashFlowForecastPageSnapshot>("cash-flow-forecast-page:7:0:60"), Times.Once));
        var latestSelection = ClickHorizon(context, 30);
        await handler.Started(30);
        // The fetch can start before the renderer flushes the snapshot paint when the click is
        // dispatched while the 90-day completion still holds the renderer, so wait for the paint.
        cut.WaitForAssertion(() => Assert.Contains("LATEST", cut.Markup));

        staleRead.SetResult(Snapshot(Forecast("STALE", 60)));
        await staleSelection;
        Assert.Contains("LATEST", cut.Markup);
        Assert.DoesNotContain("STALE", cut.Markup);
        Assert.DoesNotContain(60, handler.RequestedHorizons);
        snapshots.Verify(service => service.SetAsync("cash-flow-forecast-page:7:0:60", It.IsAny<CashFlowForecastPageSnapshot>()), Times.Never);
        handler.Complete(Forecast("LATEST", 30));
        await latestSelection;
    }

    [Fact]
    public async Task NoActivityRefresh_ReplacesPreviouslyPopulatedSnapshot()
    {
        var snapshots = Snapshots(Forecast("CACHED", 90));
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        var forecast = Forecast("EMPTY", 90);
        forecast.HasForecastableActivity = false;
        forecast.ExpectedTransactions = [];
        handler.Complete(forecast);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("No recurring income or payments in the next 90 days", cut.Markup);
            Assert.Equal("100.00 EMPTY", cut.Find("[data-testid='forecast-balance']").TextContent);
            Assert.Empty(cut.FindAll("[data-testid='forecast-answer'], input[type='range'], .fm-fc-days"));
            Assert.DoesNotContain("Salary", cut.Markup);
            snapshots.Verify(service => service.SetAsync(_key, It.Is<CashFlowForecastPageSnapshot>(snapshot =>
                snapshot.Model != null && !snapshot.Model.Forecast.HasForecastableActivity
                && snapshot.Model.Forecast.ExpectedTransactions.Count == 0)), Times.Once);
        });
    }

    [Fact]
    public async Task SelectingNewHorizon_CancelsPreviousLoadAndKeepsLatestForecast()
    {
        var handler = new ForecastHandler();
        await using var context = CreateContext(handler);
        var cut = context.Render<CashFlowForecastPage>();
        cut.WaitForAssertion(() => Assert.Contains("INITIAL", cut.Markup));

        var staleSelection = ClickHorizon(context, 60);
        await handler.SixtyDayRequestStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(1),
            Xunit.TestContext.Current.CancellationToken);

        await ClickHorizon(context, 30);
        await staleSelection.WaitAsync(TimeSpan.FromSeconds(1), Xunit.TestContext.Current.CancellationToken);

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("LATEST", cut.Markup);
            Assert.DoesNotContain("STALE", cut.Markup);
            Assert.DoesNotContain("Loading the forecast", cut.Markup);
        });
        Assert.True(handler.SixtyDayRequestCancelled.Task.IsCompletedSuccessfully);
        Assert.Equal("Cash flow forecast", cut.FindComponent<FinanceManager.Components.Shared.Components.PageHeader>().Instance.Title);
        Assert.Equal(30, context.Actions.FindComponent<MudToggleGroup<int>>().Instance.GetState(group => group.Value));
    }

    [Fact]
    public async Task ChoosingADay_ShowsItsBalanceAndPayments_UntilEscapeOrTheStartButton()
    {
        await using var context = CreateContext(new DeferredForecastHandler(), Snapshots(Payments()));
        var cut = context.Render<CashFlowForecastPage>();
        Assert.Equal("Today, 16 Sep", Caption(cut));

        await cut.InvokeAsync(() => cut.FindAll(".fm-fc-days rect")[2].ClickAsync(new()));
        Assert.Equal("Fri, 18 Sep, in 2 days", Caption(cut));
        Assert.Equal("170.00 PLN", Balance(cut));
        Assert.Equal("Rent -20.00, Water -10.00", cut.Find("[data-testid='forecast-day-payments']").TextContent.Trim());
        Assert.Equal(["Rent", "Water"], cut.FindAll(".fm-fcrows-row--chosen span").Select(name => name.TextContent.Split(' ')[0]));
        Assert.Equal(2, cut.FindAll(".fm-fcrows-mark[aria-pressed='true']").Count);
        Assert.Equal(2, cut.FindAll(".fm-fclist-row[aria-pressed='true']").Count);
        Assert.Contains("Friday 18 September, in 2 days, balance 170.00 PLN. Rent -20.00, Water -10.00", Slider(cut).GetAttribute("aria-valuetext"));

        await cut.InvokeAsync(() => cut.Find(".fm-fc-back").ClickAsync(new()));
        Assert.Equal("100.00 PLN", Balance(cut));
        Assert.Empty(cut.FindAll(".fm-fc-back, [aria-pressed='true'], .fm-fc-cursor"));

        await cut.InvokeAsync(() => cut.Find(".fm-fcrows-mark").ClickAsync(new()));
        Assert.Equal("200.00 PLN", Balance(cut));
        await cut.InvokeAsync(() => cut.Find(".fm-fcrows-mark").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));
        Assert.Equal("100.00 PLN", Balance(cut));
    }

    [Fact]
    public async Task Slider_MovesByDayAndByPaymentDay()
    {
        await using var context = CreateContext(new DeferredForecastHandler(), Snapshots(Payments()));
        var cut = context.Render<CashFlowForecastPage>();

        await cut.InvokeAsync(() => Slider(cut).InputAsync("5"));
        Assert.Equal("Mon, 21 Sep, in 5 days", Caption(cut));
        Assert.Contains("No payments. Next: Rent, 18\u00a0Oct", cut.Find("[data-testid='forecast-day-payments']").TextContent);

        // The browser moves its slider as well; that input must not count.
        await PressAsync("PageDown", "14");
        Assert.Equal("Sun, 18 Oct, in 32 days", Caption(cut));
        await PressAsync("PageUp", "23");
        Assert.Equal("Fri, 18 Sep, in 2 days", Caption(cut));
        await PressAsync("PageUp", null);
        Assert.Equal("Thu, 17 Sep, tomorrow", Caption(cut));
        await PressAsync("PageUp", null);
        Assert.Equal("Today, 16 Sep", Caption(cut));

        async Task PressAsync(string key, string? browserValue)
        {
            await cut.InvokeAsync(() => Slider(cut).KeyDownAsync(new KeyboardEventArgs { Key = key }));
            if (browserValue is not null) await cut.InvokeAsync(() => Slider(cut).InputAsync(browserValue));
        }
    }

    [Fact]
    public async Task Slider_UpdatesOnlyPaymentGroupsAffectedBySelection()
    {
        await using var context = CreateContext(new DeferredForecastHandler(), Snapshots(Payments()));
        var cut = context.Render<CashFlowForecastPage>();
        var regions = cut.FindComponents<ForecastSelectionRegion>();
        var chart = Assert.Single(regions, region => region.FindAll(".fm-fc-days").Count == 1);
        var october = regions.Where(region => region.FindAll("button[aria-label*='October']").Count > 0).ToArray();
        Assert.Equal(2, october.Length);
        var octoberRenderCounts = october.Select(region => region.RenderCount).ToArray();
        var chartRenderCount = chart.RenderCount;

        await Slider(cut).InputAsync("2");
        Assert.Equal(4, cut.FindAll("button[aria-pressed='true']").Count);
        Assert.Equal(octoberRenderCounts, october.Select(region => region.RenderCount));
        Assert.Equal(chartRenderCount, chart.RenderCount);

        await Slider(cut).InputAsync("32");
        Assert.Equal(2, cut.FindAll("button[aria-pressed='true'][aria-label*='October']").Count);
        Assert.Empty(cut.FindAll("button[aria-pressed='true'][aria-label*='September']"));
        Assert.Single(cut.FindAll(".fm-fcrows-row--chosen"));

        await Slider(cut).InputAsync("33");
        Assert.Empty(cut.FindAll("button[aria-pressed='true'], .fm-fcrows-row--chosen"));
        Assert.Equal(chartRenderCount, chart.RenderCount);
    }

    [Fact]
    public async Task ChosenDay_SurvivesARefreshButNotAnotherPeriod()
    {
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, Snapshots(Payments()));
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        await cut.InvokeAsync(() => cut.FindAll(".fm-fc-days rect")[2].ClickAsync(new()));

        var refreshed = Payments();
        refreshed.ExpectedTransactions[1].Description = "New rent";
        handler.Complete(refreshed);
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("New rent", cut.Find("[data-testid='forecast-day-payments']").TextContent);
            Assert.Equal(2, cut.FindAll("button[aria-pressed='true'][aria-label^='New rent']").Count);
            Assert.Contains("New rent", cut.Find(".fm-fcrows-row--chosen span").TextContent);
        });

        await cut.Find(".fm-fclist-row[aria-label^='New rent']").ClickAsync(new());
        Assert.Equal("Today, 16 Sep", Caption(cut));
        await cut.FindAll(".fm-fc-days rect")[2].ClickAsync(new());

        var selection = ClickHorizon(context, 30);
        await handler.Started(30);
        handler.Complete(Forecast("PLN", 30));
        await selection;
        Assert.Equal("Today, 16 Sep", Caption(cut));
    }

    [Fact]
    public async Task ChosenDay_IsClearedWhenARefreshLeavesNoPayments()
    {
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, Snapshots(Payments()));
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        await cut.InvokeAsync(() => cut.FindAll(".fm-fc-days rect")[2].ClickAsync(new()));

        var refreshed = Payments();
        refreshed.ExpectedTransactions = [];
        handler.Complete(refreshed);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='forecast-empty']")));
        Assert.Empty(cut.FindAll(".fm-fc-back"));
        Assert.Equal("Today, 16 Sep", Caption(cut));
    }

    [Fact]
    public async Task Marks_SayWhatTheyAre()
    {
        await using var context = CreateContext(new DeferredForecastHandler(), Snapshots(Payments()));
        var cut = context.Render<CashFlowForecastPage>();

        var income = cut.Find(".fm-fcrows-mark--income");
        Assert.Equal("Salary, income, Thursday 17 September, +100.00 PLN", income.GetAttribute("aria-label"));
        Assert.Equal("Income · Thu, 17 Sep · +100.00 PLN", income.GetAttribute("data-tip"));
        var payment = cut.Find(".fm-fcrows-mark[aria-label^='Water']");
        Assert.Equal("Water, quarterly payment, Friday 18 September, -10.00 PLN", payment.GetAttribute("aria-label"));
        Assert.Equal("Payment · Fri, 18 Sep · -10.00 PLN", payment.GetAttribute("data-tip"));
    }

    [Fact]
    public async Task SavedForecastOfAnEarlierDay_IsNotCalledToday()
    {
        await using var context = CreateContext(new DeferredForecastHandler(), Snapshots(Payments()), new DateTime(2026, 9, 18, 8, 0, 0, DateTimeKind.Utc));
        var cut = context.Render<CashFlowForecastPage>();

        Assert.Equal("As of 16 Sep", Caption(cut));
        await cut.InvokeAsync(() => cut.FindAll(".fm-fc-days rect")[2].ClickAsync(new()));
        Assert.Equal("Fri, 18 Sep", Caption(cut));
        Assert.Equal("16 Sep", cut.Find(".fm-fc-back").TextContent);
    }

    [Fact]
    public async Task SavedForecastWithoutPayments_NamesItsOwnLastDay()
    {
        var forecast = Forecast("PLN", 90);
        forecast.ExpectedTransactions = [];
        await using var context = CreateContext(new DeferredForecastHandler(), Snapshots(forecast), new DateTime(2026, 12, 31, 8, 0, 0, DateTimeKind.Utc));
        var cut = context.Render<CashFlowForecastPage>();

        Assert.Equal("No recurring income or payments until 15 Dec", cut.Find("[data-testid='forecast-empty'] h2").TextContent);
    }

    [Fact]
    public async Task ForecastWithoutBalances_IsNeverShown()
    {
        var unusable = Forecast("UNUSABLE", 90);
        unusable.ForecastSeries = [];
        var snapshots = Snapshots(unusable);
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, snapshots);
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);
        Assert.Contains("Loading the forecast", cut.Markup);
        Assert.DoesNotContain("UNUSABLE", cut.Markup);

        handler.Complete(unusable);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='forecast-error']")));
        Assert.Empty(cut.FindAll("[data-testid='forecast-balance']"));
        snapshots.Verify(service => service.SetAsync(It.IsAny<string>(), It.IsAny<CashFlowForecastPageSnapshot>()), Times.Never);
    }

    [Fact]
    public async Task RefreshWithoutBalances_KeepsTheSavedForecast()
    {
        var handler = new DeferredForecastHandler();
        await using var context = CreateContext(handler, Snapshots(Forecast("CACHED", 90)));
        var cut = context.Render<CashFlowForecastPage>();
        await handler.Started(90);

        var unusable = Forecast("UNUSABLE", 90);
        unusable.ForecastSeries = [];
        handler.Complete(unusable);

        cut.WaitForAssertion(() => Assert.Contains("Couldn't refresh", cut.Markup));
        Assert.Equal("100.00 CACHED", Balance(cut));
    }

    [Fact]
    public async Task EscapeOnTheStartButton_MovesTheFocusToTheSlider()
    {
        await using var context = CreateContext(new DeferredForecastHandler(), Snapshots(Payments()));
        var cut = context.Render<CashFlowForecastPage>();
        await cut.InvokeAsync(() => cut.Find(".fm-fcrows-mark").ClickAsync(new()));

        await cut.InvokeAsync(() => cut.Find(".fm-fc-back").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));

        context.JSInterop.VerifyFocusAsyncInvoke();
        Assert.Empty(cut.FindAll(".fm-fc-back"));
    }

    private static string Caption(IRenderedComponent<CashFlowForecastPage> cut) => cut.Find(".fm-fc-now p").TextContent;
    private static string Balance(IRenderedComponent<CashFlowForecastPage> cut) => cut.Find("[data-testid='forecast-balance']").TextContent;
    private static AngleSharp.Dom.IElement Slider(IRenderedComponent<CashFlowForecastPage> cut) => Assert.Single(cut.FindAll("input[aria-label='Forecast day']"));

    private static CashFlowForecast Payments()
    {
        var start = new DateTime(2026, 9, 16, 0, 0, 0, DateTimeKind.Utc);
        var (salary, rent, water) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var forecast = Forecast("PLN", 90);
        forecast.ForecastSeries = [new(start, 100m), new(start.AddDays(1), 200m), new(start.AddDays(2), 170m), new(start.AddDays(32), 150m)];
        forecast.ExpectedTransactions =
        [
            new() { PatternId = salary, Description = "Salary", Date = start.AddDays(1), Amount = 100m, Cadence = RecurringCadence.Monthly },
            new() { PatternId = rent, Description = "Rent", Date = start.AddDays(2), Amount = -20m, Cadence = RecurringCadence.Monthly },
            new() { PatternId = water, Description = "Water", Date = start.AddDays(2), Amount = -10m, Cadence = RecurringCadence.Quarterly },
            new() { PatternId = rent, Description = "Rent", Date = start.AddDays(32), Amount = -20m, Cadence = RecurringCadence.Monthly }
        ];
        return forecast;
    }

    private static Task ClickHorizon(ForecastContext context, int horizonDays) =>
        context.Actions.InvokeAsync(() => context.Actions.Find($"[aria-label='{horizonDays} days']").ClickAsync(new()));

    private static ForecastContext CreateContext(HttpMessageHandler handler, Mock<ISnapshotService>? snapshots = null, DateTime? utcNow = null)
    {
        var context = new ForecastContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();

        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession
        {
            UserId = 7,
            UserName = "guest",
            Password = string.Empty,
            UserRole = UserRole.User
        });
        context.Services.AddSingleton(login.Object);

        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(new SnapshotRefreshCoordinator(
            (snapshots ?? new Mock<ISnapshotService>()).Object, NullLogger<SnapshotRefreshCoordinator>.Instance));

        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(service => service.UtcNow).Returns(utcNow ?? new DateTime(2026, 9, 16, 12, 0, 0, DateTimeKind.Utc));
        context.Services.AddSingleton(clock.Object);

        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new CashFlowForecastHttpClient(httpClient));
        context.Actions = context.Render<SectionOutlet>(parameters => parameters.Add(outlet => outlet.SectionName, "page-actions"));
        return context;
    }

    private static Mock<ISnapshotService> Snapshots(CashFlowForecast forecast)
    {
        var snapshots = new Mock<ISnapshotService>();
        snapshots.Setup(service => service.GetAsync<CashFlowForecastPageSnapshot>(_key)).ReturnsAsync(Snapshot(forecast));
        return snapshots;
    }

    private static CashFlowForecastPageSnapshot Snapshot(CashFlowForecast forecast) => new()
    {
        UserId = 7,
        CurrencyId = 0,
        HorizonDays = forecast.HorizonDays,
        Model = new CashFlowForecastPageModel(forecast, "PLN")
    };

    private static CashFlowForecast Forecast(string currency, int horizonDays) => new()
    {
        UserId = 7,
        CurrencyId = 0,
        Currency = currency,
        HorizonDays = horizonDays,
        AsOfDate = new DateTime(2026, 9, 16),
        HasForecastableActivity = true,
        HistoricalSeries = [new TimeSeriesModel(new DateTime(2026, 9, 15), 50m)],
        ForecastSeries = [new TimeSeriesModel(new DateTime(2026, 9, 16), 100m), new TimeSeriesModel(new DateTime(2026, 9, 16).AddDays(horizonDays), 200m)],
        ExpectedTransactions = [new CashFlowForecastTransaction { Description = "Salary", Date = new DateTime(2026, 9, 17), Amount = 100m, Cadence = RecurringCadence.Monthly }]
    };

    /// <summary>The period buttons are in the app bar, which is not part of the page.</summary>
    private sealed class ForecastContext : BunitContext
    {
        public IRenderedComponent<SectionOutlet> Actions { get; set; } = null!;
    }

    private sealed class DeferredForecastHandler : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<int, TaskCompletionSource<HttpResponseMessage>> _responses = [];
        private readonly ConcurrentDictionary<int, TaskCompletionSource> _started = [];
        public ConcurrentBag<int> RequestedHorizons { get; } = [];

        public void Reset(int horizonDays)
        {
            _responses[horizonDays] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _started[horizonDays] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Task Started(int horizonDays)
        {
            return _started.GetOrAdd(horizonDays, _ => new(TaskCreationOptions.RunContinuationsAsynchronously))
                .Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        }

        public void Complete(CashFlowForecast forecast) => _responses[forecast.HorizonDays].TrySetResult(new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(forecast)
        });

        public void Fail(int horizonDays) => _responses[horizonDays].TrySetException(new HttpRequestException("Test refresh failure"));

        public void Empty(int horizonDays) => _responses[horizonDays].TrySetResult(new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create<CashFlowForecast?>(null)
        });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var horizon = CashFlowForecastHorizons.All.Single(days => request.RequestUri!.Query.Contains($"horizonDays={days}", StringComparison.Ordinal));
            var response = _responses.GetOrAdd(horizon, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
            RequestedHorizons.Add(horizon);
            _started.GetOrAdd(horizon, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
            return response.Task;
        }
    }

    private sealed class ForecastHandler : HttpMessageHandler
    {
        public TaskCompletionSource SixtyDayRequestStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SixtyDayRequestCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var query = request.RequestUri!.Query;
            if (query.Contains("horizonDays=60", StringComparison.Ordinal))
            {
                SixtyDayRequestStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    SixtyDayRequestCancelled.TrySetResult();
                    throw;
                }

                return Forecast("STALE", 60);
            }

            return query.Contains("horizonDays=30", StringComparison.Ordinal)
                ? Forecast("LATEST", 30)
                : Forecast("INITIAL", 90);
        }

        private static HttpResponseMessage Forecast(string currency, int horizonDays) => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new CashFlowForecast
            {
                Currency = currency,
                HorizonDays = horizonDays,
                AsOfDate = new DateTime(2026, 9, 16),
                HistoricalSeries = [new TimeSeriesModel(new DateTime(2026, 9, 16), 100m)],
                ForecastSeries = [new TimeSeriesModel(new DateTime(2026, 9, 16), 100m)]
            })
        };
    }
}