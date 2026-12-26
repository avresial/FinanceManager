using Bunit;
using Bunit.TestDoubles;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Components.Cards;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Liabilities;
using FinanceManager.Components.Features.Dashboard.Components.Cards.TimeSeries;
using FinanceManager.Components.Features.Dashboard.HttpClients;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Moq;
using MudBlazor.Services;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DashboardComponent = FinanceManager.Components.Features.Dashboard.Components.Dashboard;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components;

[Trait("Category", "Unit")]
public class DashboardRefreshIndicatorTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);

    private static readonly string[] _rangeDependentCards =
    [
        DashboardCards.NetWorth, DashboardCards.NetCashFlow, DashboardCards.ClosingBalance, DashboardCards.Labels,
        DashboardCards.Assets, DashboardCards.Liabilities, DashboardCards.Expenses,
    ];

    private static readonly string[] _rangeIndependentCards =
    [
        DashboardCards.CashFlowForecast, DashboardCards.Insights, DashboardCards.FinancialAlerts,
        DashboardCards.RecurringTransactions, DashboardCards.TransactionLog,
    ];

    [Fact]
    public void InitialLoad_ShowsNoRefreshIndicator()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);

        var cut = context.Render<DashboardComponent>();

        Assert.Empty(cut.FindAll(".mud-progress-linear"));
    }

    // The default range ends at the end of today (UTC), not at the moment the page opened, so
    // entries posted later today are requested and the range is the same on every visit that day. #1120
    [Fact]
    public void InitialLoad_RequestsDefaultRangeEndingAtEndOfTodayUtc()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);

        var cut = context.Render<DashboardComponent>();
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        var expected = DateRangeHelper.GetDefaultDashboardRange(DateTime.UtcNow);
        Assert.Equal(expected, (cut.Instance.StartDate, cut.Instance.EndDate));
        var query = System.Web.HttpUtility.ParseQueryString(handler.RequestUri(0).Query);
        Assert.Null(query["defaultRange"]);
        Assert.Equal(expected.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), query["start"]);
        Assert.Equal(expected.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), query["end"]);
    }

    [Fact]
    public async Task DefaultOverviewFailure_UsesSameFallbackAndDatesAfterManualReselectionAndRetry()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);
        var before = DateTime.UtcNow;
        var cut = context.Render<DashboardComponent>();
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);
        handler.Fail(0);

        cut.WaitForAssertion(() => Assert.Contains("Individual cards use the time", cut.Find(".mud-alert").TextContent), _timeout);
        var fallback = cut.FindComponent<Stub<NetWorthTimeSeriesCard>>().Instance.Parameters.Get(x => x.EndDateTime);
        Assert.InRange(fallback, before, DateTime.UtcNow);

        await ChangeRange(cut, cut.Instance.StartDate, cut.Instance.EndDate);
        cut.WaitForAssertion(() => Assert.Equal(handler.RequestUri(0), handler.RequestUri(1)), _timeout);
        handler.Fail(1);
        cut.WaitForAssertion(() => Assert.Contains("Individual cards use the time", cut.Find(".mud-alert").TextContent), _timeout);
        Assert.Equal(fallback, cut.FindComponent<Stub<NetWorthTimeSeriesCard>>().Instance.Parameters.Get(x => x.EndDateTime));

        // A late re-render can replace the button between finding and clicking it; retry with a fresh lookup.
        cut.WaitForAssertion(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == "Retry").Click(), _timeout);
        cut.WaitForAssertion(() => Assert.Equal(handler.RequestUri(0), handler.RequestUri(2)), _timeout);
    }

    [Fact]
    public async Task RangeChange_ShowsIndicatorOnRangeDependentCardsOnly_AndClearsWhenFreshDataArrives()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);
        var cut = await RenderLoaded(context, handler);
        Assert.Empty(cut.FindAll(".mud-progress-linear"));

        var (start, end) = NewRange();
        await ChangeRange(cut, start, end);

        cut.WaitForAssertion(() => Assert.Equal(_rangeDependentCards.Length, cut.FindAll(".mud-progress-linear").Count), _timeout);
        foreach (var cardId in _rangeDependentCards)
            Assert.True(FrameOf(cut, cardId).IsRefreshing, $"{cardId} should show the indicator");
        foreach (var cardId in _rangeIndependentCards)
            Assert.False(FrameOf(cut, cardId).IsRefreshing, $"{cardId} should not show the indicator");
        // The cards keep the period of the data they actually display until the new data arrives.
        Assert.NotEqual(start, DisplayedStart(cut));

        handler.Complete(1, Overview(start, end));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-progress-linear")), _timeout);
        Assert.Equal(start, DisplayedStart(cut));
        Assert.Empty(cut.FindAll(".mud-alert"));
    }

    [Fact]
    public async Task SupersededResponse_DoesNotClearIndicatorOfTheLatestRequest()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);
        var cut = await RenderLoaded(context, handler);

        var (firstStart, firstEnd) = NewRange(10);
        await ChangeRange(cut, firstStart, firstEnd);
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Count), _timeout);

        var (latestStart, latestEnd) = NewRange(20);
        await ChangeRange(cut, latestStart, latestEnd);
        cut.WaitForAssertion(() => Assert.Equal(3, handler.Count), _timeout);

        // The older request answers last-but-first: it must neither clear the indicator nor repaint.
        // Waiting until the client has consumed the stale body proves the response was really delivered;
        // the component then gets several turns to (wrongly) react, checking the invariant after each.
        var originalStart = DisplayedStart(cut);
        await handler.CompleteAndWaitUntilRead(1, Overview(firstStart, firstEnd));
        for (var turn = 0; turn < 20; turn++)
        {
            await cut.InvokeAsync(Task.Yield);
            Assert.Equal(_rangeDependentCards.Length, cut.FindAll(".mud-progress-linear").Count);
            Assert.Equal(originalStart, DisplayedStart(cut));
        }

        handler.Complete(2, Overview(latestStart, latestEnd));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-progress-linear")), _timeout);
        Assert.Equal(latestStart, DisplayedStart(cut));
    }

    [Fact]
    public async Task FailedRefresh_KeepsDataAndPeriod_ShowsAlertWithRetry_AndRetryRecovers()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);
        var cut = await RenderLoaded(context, handler);
        var originalStart = DisplayedStart(cut);

        var (start, end) = NewRange();
        end = end.AddHours(14).AddTicks(12345);
        await ChangeRange(cut, start, end);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-progress-linear")), _timeout);

        var customQuery = System.Web.HttpUtility.ParseQueryString(handler.RequestUri(1).Query);
        Assert.Equal(start.ToString("O", CultureInfo.InvariantCulture), customQuery["start"]);
        Assert.Equal(end.ToString("O", CultureInfo.InvariantCulture), customQuery["end"]);
        handler.Fail(1);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-progress-linear")), _timeout);
        Assert.Contains("Couldn't load the selected period", cut.Find(".mud-alert").TextContent);
        Assert.Equal(originalStart, DisplayedStart(cut));
        Assert.NotEmpty(cut.FindComponents<Stub<NetWorthTimeSeriesCard>>());

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Retry").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-progress-linear")), _timeout);
        Assert.Empty(cut.FindAll(".mud-alert"));

        Assert.Equal(handler.RequestUri(1), handler.RequestUri(2));
        handler.Complete(2, Overview(start, end));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-progress-linear")), _timeout);
        Assert.Equal(start, DisplayedStart(cut));
        Assert.Empty(cut.FindAll(".mud-alert"));
    }

    [Fact]
    public async Task Overview_RefreshesEachCardsSkippedCurrenciesEvenWhenAmountsAreUnchanged()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);
        var stored = Overview(DateTime.UtcNow.Date.AddDays(-7), DateTime.UtcNow);
        stored.NetCashFlowSkippedCurrencies = ["USD"];
        stored.NetWorthSkippedCurrencies = ["EUR"];
        stored.ClosingBalanceSkippedCurrencies = ["GBP"];
        var snapshots = Mock.Get(context.Services.GetRequiredService<ISnapshotService>());
        snapshots.Setup(x => x.GetAsync<DashboardOverviewSnapshot>(It.IsAny<string>()))
            .ReturnsAsync(DashboardOverviewSnapshot.FromDto(stored));

        var cut = context.Render<DashboardComponent>();
        IReadOnlyList<string> Skipped() => cut.FindComponent<Stub<NetCashFlowOverviewCard>>()
            .Instance.Parameters.Get(x => x.Model)!.SkippedCurrencies;
        IReadOnlyList<string> ClosingSkipped() => cut.FindComponent<Stub<ClosingBalanceOverviewCard>>()
            .Instance.Parameters.Get(x => x.Model)!.SkippedCurrencies;
        cut.WaitForAssertion(() => Assert.Equal(["USD"], Skipped()), _timeout);
        Assert.Equal(["EUR"], NetWorthModel(cut)!.SkippedCurrencies);
        Assert.Equal(["GBP"], ClosingSkipped());
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        var fresh = Overview(cut.Instance.StartDate, cut.Instance.EndDate);
        fresh.NetCashFlowSeries = stored.NetCashFlowSeries;
        fresh.NetWorthSeries = stored.NetWorthSeries;
        fresh.ClosingBalanceSeries = stored.ClosingBalanceSeries;
        fresh.ClosingBalanceSkippedCurrencies = ["GBX"];
        handler.Complete(0, fresh);
        cut.WaitForAssertion(() => Assert.Empty(Skipped()), _timeout);
        Assert.Empty(NetWorthModel(cut)!.SkippedCurrencies);
        Assert.Equal(["GBX"], ClosingSkipped());
        cut.WaitForAssertion(() => snapshots.Verify(x => x.SetAsync(It.IsAny<string>(),
            It.Is<DashboardOverviewSnapshot>(snapshot => snapshot.NetCashFlowSkippedCurrencies.Count == 0
                && snapshot.NetWorthSkippedCurrencies.Count == 0
                && snapshot.ClosingBalanceSkippedCurrencies.SequenceEqual(new[] { "GBX" }))), Times.Once), _timeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HydratedAssetsDistribution_RefreshesOnce_AndRetainsSnapshotOnError(bool fails)
    {
        var handler = new OverviewHandler();
        var stored = Overview(DateTime.UtcNow.Date.AddDays(-7), DateTime.UtcNow);
        stored.AssetsPerType = [new("Stock", 300m)];
        stored.AssetsPerPosition = [new("Investment", 300m)];
        using var context = CreateContext(handler);
        var snapshots = Mock.Get(context.Services.GetRequiredService<ISnapshotService>());
        snapshots.Setup(x => x.GetAsync<DashboardOverviewSnapshot>(It.IsAny<string>()))
            .ReturnsAsync(DashboardOverviewSnapshot.FromDto(stored));
        var cut = context.Render<DashboardComponent>();
        decimal DisplayedStock() => cut.FindComponent<Stub<AssetsDistributionOverviewCard>>().Instance.Parameters.Get(x => x.Model)!.TypeData.Single().Value;
        cut.WaitForAssertion(() => Assert.Equal(300m, DisplayedStock()), _timeout);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        if (fails)
        {
            handler.Fail(0);
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-alert")), _timeout);
            Assert.Equal(300m, DisplayedStock());
            snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<DashboardOverviewSnapshot>()), Times.Never);
        }
        else
        {
            var fresh = Overview(cut.Instance.StartDate, cut.Instance.EndDate);
            var heldNetWorth = NetWorthModel(cut);
            fresh.NetWorthSeries = stored.NetWorthSeries;
            fresh.AssetsPerType = [new("Stock", 420m)];
            fresh.AssetsPerPosition = [new("Investment", 420m)];
            handler.Complete(0, fresh);
            cut.WaitForAssertion(() => Assert.Equal(420m, DisplayedStock()), _timeout);
            Assert.Same(heldNetWorth, NetWorthModel(cut));
            cut.WaitForAssertion(() => snapshots.Verify(x => x.SetAsync("dashboard-overview:v4:1:0",
                It.Is<DashboardOverviewSnapshot>(snapshot => snapshot.AssetsPerType.Single().Value == 420m)), Times.Once), _timeout);
        }
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task CardRevealedAfterRefresh_ReceivesRefreshedModelAndPeriod()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler, renderCardsImmediately: false);
        var cut = context.Render<DashboardComponent>();
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);
        handler.Complete(0, Overview(cut.Instance.StartDate, cut.Instance.EndDate));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindComponents<LazyMount>()), _timeout);
        Assert.Empty(cut.FindComponents<Stub<AssetsDistributionOverviewCard>>());

        var (start, end) = NewRange();
        await ChangeRange(cut, start, end);
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Count), _timeout);
        var fresh = Overview(start, end);
        fresh.AssetsPerType = [new("Stock", 420m)];
        // The overview is saved after it is applied; no card renders it yet, so the write is the signal.
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Mock.Get(context.Services.GetRequiredService<ISnapshotService>())
            .Setup(x => x.SetAsync(It.IsAny<string>(), It.Is<DashboardOverviewSnapshot>(snapshot => snapshot.AssetsPerType.Single().Value == 420m)))
            .Callback(() => saved.TrySetResult())
            .Returns(Task.CompletedTask);
        handler.Complete(1, fresh);
        await saved.Task.WaitAsync(_timeout, Xunit.TestContext.Current.CancellationToken);
        await cut.InvokeAsync(() => { });
        Assert.Equal(start, cut.Instance.StartDate);
        Assert.Empty(cut.FindComponents<Stub<AssetsDistributionOverviewCard>>());

        // Reveal the cards the way the browser observer would, through the reference each placeholder registered.
        foreach (var invocation in context.JSInterop.Invocations["financeManager.observeLazyMount"])
            await cut.InvokeAsync(((DotNetObjectReference<LazyMount>)invocation.Arguments[1]!).Value.Reveal);

        var assets = cut.FindComponent<Stub<AssetsDistributionOverviewCard>>().Instance.Parameters;
        Assert.Equal(420m, assets.Get(x => x.Model)!.TypeData.Single().Value);
        Assert.Equal(start, assets.Get(x => x.StartDateTime));
        Assert.Equal(end, assets.Get(x => x.EndDateTime));
    }

    [Fact]
    public async Task ReRenderWithoutNewData_KeepsCardModelInstances_UntilFreshOverviewArrives()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);
        var cut = await RenderLoaded(context, handler);
        var netWorth = NetWorthModel(cut);
        var assets = cut.FindComponent<Stub<AssetsDistributionOverviewCard>>().Instance.Parameters.Get(x => x.Model);

        // The range change re-renders the dashboard (refresh indicator) before any new data exists.
        var (start, end) = NewRange();
        await ChangeRange(cut, start, end);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-progress-linear")), _timeout);
        Assert.Same(netWorth, NetWorthModel(cut));
        Assert.Same(assets, cut.FindComponent<Stub<AssetsDistributionOverviewCard>>().Instance.Parameters.Get(x => x.Model));

        handler.Complete(1, Overview(start, end));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-progress-linear")), _timeout);
        Assert.NotSame(netWorth, NetWorthModel(cut));
        Assert.Equal(start, NetWorthModel(cut)!.Series.Single().DateTime);
    }

    private static TimeSeriesCardModel? NetWorthModel(IRenderedComponent<DashboardComponent> cut) =>
        cut.FindComponent<Stub<NetWorthTimeSeriesCard>>().Instance.Parameters.Get(x => x.Model);

    private static (DateTime Start, DateTime End) NewRange(int days = 10)
    {
        var end = DateTime.UtcNow.Date.AddDays(-days);
        return (end.AddDays(-7), end);
    }

    [Fact]
    public async Task LayoutSavedWithTheSavingsRateCard_ShowsWhatYouKeepInItsPlace()
    {
        var handler = new OverviewHandler();
        using var context = CreateContext(handler);
        Mock.Get(context.Services.GetRequiredService<ISnapshotService>())
            .Setup(x => x.GetAsync<DashboardCardVisibilitySnapshot>("dashboard-card-visibility:1"))
            .ReturnsAsync(new DashboardCardVisibilitySnapshot
            {
                CardOrder = ["net-cash-flow", "savings-rate", "net-worth"],
                CardWidths = { ["savings-rate"] = DashboardCardWidth.Third },
            });
        var cut = await RenderLoaded(context, handler);

        // Cards missing from a saved order go beside their default neighbours, so only the saved ones are compared.
        string[] saved = ["net-cash-flow", "savings-rate", "net-worth"];
        Assert.Equal(saved, cut.FindAll("[data-card]").Select(card => card.GetAttribute("data-card")).Where(id => saved.Contains(id)));
        Assert.Single(cut.FindComponents<Stub<SavingsRateCard>>());
        Assert.Equal("What you keep", DashboardCards.All.Single(card => card.Id == "savings-rate").Title);
    }

    private static async Task<IRenderedComponent<DashboardComponent>> RenderLoaded(BunitContext context, OverviewHandler handler)
    {
        var cut = context.Render<DashboardComponent>();
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);
        handler.Complete(0, Overview(cut.Instance.StartDate, cut.Instance.EndDate));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindComponents<Stub<NetWorthTimeSeriesCard>>()), _timeout);
        await cut.InvokeAsync(async () => await Task.Delay(50));
        return cut;
    }

    private static Task ChangeRange(IRenderedComponent<DashboardComponent> cut, DateTime start, DateTime end) =>
        cut.InvokeAsync(() => cut.Instance.DateChanged((start, end)));

    private static DateTime DisplayedStart(IRenderedComponent<DashboardComponent> cut) =>
        cut.FindComponent<Stub<NetWorthTimeSeriesCard>>().Instance.Parameters.Get(x => x.StartDateTime);

    // Each card sits in its own frame; the stub's marker attribute says which card that is.
    private static RefreshingCardFrame FrameOf(IRenderedComponent<DashboardComponent> cut, string cardId) =>
        cut.FindComponents<RefreshingCardFrame>()
            .Single(frame => frame.FindAll($"[data-card='{cardId}']").Count > 0).Instance;

    private static DashboardOverviewDto Overview(DateTime start, DateTime end)
    {
        List<NameValueResult> values = [new() { Name = "Item", Value = 10 }];
        return new DashboardOverviewDto
        {
            UserId = 1,
            CurrencyId = DefaultCurrency.PLN.Id,
            StartDate = start,
            EndDate = end,
            NetWorthSeries = [new(start, 10)],
            NetCashFlowSeries = [new(start, 5)],
            ClosingBalanceSeries = [new(start, 7)],
            LiabilitiesPerType = values,
            LiabilitiesPerPosition = values,
            LabelsValue = values,
            AssetsPerType = values,
            AssetsPerPosition = values,
            ExpenseDistribution = values,
        };
    }

    private static BunitContext CreateContext(OverviewHandler handler, bool renderCardsImmediately = true)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();

        AddCardStub<NetWorthTimeSeriesCard>(context, DashboardCards.NetWorth);
        AddCardStub<NetCashFlowOverviewCard>(context, DashboardCards.NetCashFlow);
        AddCardStub<SavingsRateCard>(context, DashboardCards.SavingsRate);
        AddCardStub<CashFlowForecastCard>(context, DashboardCards.CashFlowForecast);
        AddCardStub<ClosingBalanceOverviewCard>(context, DashboardCards.ClosingBalance);
        AddCardStub<FinancialLabelsListCard>(context, DashboardCards.Labels);
        AddCardStub<AssetsDistributionOverviewCard>(context, DashboardCards.Assets);
        AddCardStub<LiabilitiesDistributionOverviewCard>(context, DashboardCards.Liabilities);
        AddCardStub<ExpenseDistributionOverviewCard>(context, DashboardCards.Expenses);
        AddCardStub<FinancialInsightsCarousel>(context, DashboardCards.Insights);
        AddCardStub<FinancialAlertsCard>(context, DashboardCards.FinancialAlerts);
        AddCardStub<RecurringTransactionDetectorCard>(context, DashboardCards.RecurringTransactions);
        AddCardStub<TransactionLogCard>(context, DashboardCards.TransactionLog);
        context.ComponentFactories.AddStub<DashboardDatePicker>();
        context.ComponentFactories.AddStub<DashboardRowFiller>();
        // Most tests cover refresh behaviour, so every card renders at once instead of waiting for the viewport.
        if (renderCardsImmediately)
            context.ComponentFactories.AddStub<LazyMount>(parameters => parameters.Get(x => x.ChildContent) ?? (_ => { }));

        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 1, UserName = "tester", Password = "", UserRole = UserRole.User });
        var settings = new Mock<ISettingsService>();
        settings.Setup(x => x.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        var snapshots = new Mock<ISnapshotService>();

        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton(snapshots.Object);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(
            new SnapshotRefreshCoordinator(snapshots.Object, NullLogger<SnapshotRefreshCoordinator>.Instance));
        context.Services.AddSingleton(new DashboardCardVisibilityService(
            snapshots.Object, login.Object, NullLogger<DashboardCardVisibilityService>.Instance));
        context.Services.AddSingleton(new DashboardHttpClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }));
        return context;
    }

    private static void AddCardStub<TCard>(BunitContext context, string cardId) where TCard : IComponent =>
        context.ComponentFactories.AddStub<TCard>($"<span data-card=\"{cardId}\"></span>");

    // Every overview request waits on a test-controlled response, in the order requests arrive.
    private sealed class OverviewHandler : HttpMessageHandler
    {
        private readonly List<TaskCompletionSource<HttpResponseMessage>> _responses = [];
        private readonly List<Uri> _requestUris = [];

        public Uri RequestUri(int index)
        {
            lock (_responses) return _requestUris[index];
        }

        public int Count
        {
            get { lock (_responses) return _responses.Count; }
        }

        public void Complete(int index, DashboardOverviewDto overview) =>
            Response(index).SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(overview) });

        // Completes the request with a body that signals once the client has read and disposed it.
        public async Task CompleteAndWaitUntilRead(int index, DashboardOverviewDto overview)
        {
            var content = new SignalingJsonContent(JsonSerializer.SerializeToUtf8Bytes(overview, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Response(index).SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            await content.Read.WaitAsync(_timeout);
        }

        public void Fail(int index) =>
            Response(index).SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        private TaskCompletionSource<HttpResponseMessage> Response(int index)
        {
            lock (_responses) return _responses[index];
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_responses)
            {
                _responses.Add(response);
                _requestUris.Add(request.RequestUri!);
            }
            return response.Task;
        }
    }

    private sealed class SignalingJsonContent : HttpContent
    {
        private readonly byte[] _body;
        private readonly TaskCompletionSource _read = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SignalingJsonContent(byte[] body)
        {
            _body = body;
            Headers.ContentType = new("application/json");
        }

        public Task Read => _read.Task;

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new SignalOnDisposeStream(_body, _read));

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_body, 0, _body.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = _body.Length;
            return true;
        }

        private sealed class SignalOnDisposeStream(byte[] body, TaskCompletionSource signal) : MemoryStream(body, writable: false)
        {
            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                signal.TrySetResult();
            }
        }
    }
}