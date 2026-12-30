using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Portfolio.FeeDrag.Dtos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards.Assets;

[Trait("Category", "Unit")]
public sealed class FeeDragCardTests : IAsyncDisposable
{
    private readonly List<BunitContext> _contexts = [];
    private static readonly DateTime _asOf = new(2026, 9, 15, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string _key = $"fee-drag:v2:1:{DefaultCurrency.PLN.Id}";
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private readonly Mock<ISnapshotService> _snapshots = new();

    public async ValueTask DisposeAsync()
    {
        foreach (var context in _contexts)
            await context.DisposeAsync();
    }

    [Fact]
    public void Model_OrdersMostExpensiveFirstAndSumsThirtyYearLossPerFund()
    {
        var model = FeeDragCardModel.From(new FeeDragAnalysisResult
        {
            AnnualFeeCost = 70m,
            Holdings =
            [
                Holding(1, "Unknown", 5_000m, null),
                Holding(2, "Cheap", 10_000m, 0.001m),
                Holding(3, "Dear", 10_000m, 0.006m),
            ],
        });

        Assert.Equal(["Dear", "Cheap", "Unknown"], model.Funds.Select(fund => fund.Name));
        Assert.Equal(70m, model.AnnualFee);
        var expected = 10_000 * (Math.Pow(1.07, 30) - Math.Pow(1.069, 30))
            + 10_000 * (Math.Pow(1.07, 30) - Math.Pow(1.064, 30));
        Assert.InRange(model.MissingAfterYears, (decimal)expected - 0.01m, (decimal)expected + 0.01m);
    }

    [Fact]
    public async Task FundWithoutFee_IsNamedAndLeftOutOfTotals()
    {
        var cut = await RenderAnalysis(new FeeDragAnalysisResult
        {
            AnnualFeeCost = 20m,
            Holdings = [Holding(1, "Mystery", 5_000m, null), Holding(2, "Known", 10_000m, 0.002m)],
        });

        var rows = cut.FindAll("[data-testid='fee-drag-fund']");
        Assert.Contains("Known", rows[0].TextContent);
        Assert.Contains("0.20% a year", rows[0].TextContent);
        Assert.Contains("Mystery", rows[1].TextContent);
        Assert.Contains("Fee unknown", rows[1].TextContent);
        Assert.Contains("20.00", cut.Find("[data-testid='fee-drag-annual-fee']").TextContent);
        var note = cut.Find("[data-testid='fee-drag-note']").TextContent;
        Assert.Contains("fixed 7% growth", note);
        Assert.Contains("Leaves out 1 fund with no known fee.", note);
        Assert.Contains("Broker fees are not counted.", note);
        Assert.Empty(cut.FindAll("input"));
    }

    [Fact]
    public async Task OnePriceMissing_ListsFundAfterKnownCostsAndExplainsTotals()
    {
        var cut = await RenderAnalysis(new FeeDragAnalysisResult
        {
            AnnualFeeCost = 20m,
            Holdings = [Holding(1, "Absent", null, 0.01m), Holding(2, "Known", 10_000m, 0.002m), Holding(3, "Free", 100m, 0m)],
        });

        var rows = cut.FindAll("[data-testid='fee-drag-fund']");
        Assert.Contains("Known", rows[0].TextContent);
        Assert.Contains("Free", rows[1].TextContent);
        Assert.Contains("Absent", rows[2].TextContent);
        Assert.Contains("Price missing", rows[2].TextContent);
        Assert.Contains("Leaves out 1 fund with no price.", cut.Find("[data-testid='fee-drag-note']").TextContent);
        Assert.Equal(20m, cut.Instance.Model!.AnnualFee);
        Assert.Equal(4_154.86m, cut.Instance.Model.MissingAfterYears);
    }

    [Fact]
    public async Task AllPricesMissing_ListsFundsWithoutTotals()
    {
        var cut = await RenderAnalysis(new FeeDragAnalysisResult
        {
            Holdings = [Holding(1, "Alpha", null, 0.01m), Holding(2, "Beta", null, null)],
        });

        var rows = cut.FindAll("[data-testid='fee-drag-fund']");
        Assert.Contains("Alpha", rows[0].TextContent);
        Assert.Contains("Beta", rows[1].TextContent);
        Assert.All(rows, row => Assert.Contains("Price missing", row.TextContent));
        Assert.Empty(cut.FindAll("[data-testid='fee-drag-empty'], [data-testid='fee-drag-annual-fee'], [data-testid='fee-drag-long-term']"));
        Assert.Contains("no price", cut.Find("[data-testid='fee-drag-note']").TextContent);
    }

    [Fact]
    public async Task NoKnownFee_ShowsNoTotals()
    {
        var cut = await RenderAnalysis(new FeeDragAnalysisResult { Holdings = [Holding(1, "Mystery", 5_000m, null)] });

        Assert.NotNull(cut.Find("[data-testid='fee-drag-unknown']"));
        Assert.Empty(cut.FindAll("[data-testid='fee-drag-annual-fee']"));
        Assert.Empty(cut.FindAll("[data-testid='fee-drag-long-term']"));
        Assert.Contains("Mystery", cut.Find("[data-testid='fee-drag-fund']").TextContent);
    }

    [Fact]
    public async Task EmptyCard_RendersEmptyState()
    {
        await using var context = CreateContext(new FeeDragHandler());
        var cut = context.Render<FeeDragCard>();

        var card = cut.Find("[data-testid='fee-drag-card']");
        Assert.Contains("fm-phone-auto-height", card.ClassList);
        Assert.Contains("height:390px", card.GetAttribute("style"));
        Assert.NotNull(cut.Find("[data-testid='fee-drag-empty']"));
    }

    [Fact]
    public async Task GuestUser_FetchesFeeDragAndRendersPopulatedState()
    {
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User(-2));

        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);
        Assert.Contains("/api/Assets/GetFeeDragAnalysis/-2/", handler.Requests[0]);

        handler.Complete(0, Analysis(250m));
        cut.WaitForAssertion(() => Assert.Contains("250", cut.Find("[data-testid='fee-drag-annual-fee']").TextContent), _timeout);

        Assert.Empty(cut.FindAll("[data-testid='fee-drag-empty']"));
    }

    [Fact]
    public async Task AsOfDateChange_ReloadsOnceAndIgnoresStaleResponse()
    {
        var secondDate = _asOf.AddDays(1);
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());

        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        cut.Render(parameters => parameters.Add(component => component.AsOfDate, secondDate));
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Count), _timeout);

        handler.Complete(1, Analysis(200m));
        cut.WaitForAssertion(() => Assert.Equal(200m, cut.Instance.Model?.AnnualFee), _timeout);

        cut.Render(parameters => parameters.Add(component => component.AsOfDate, secondDate));
        Assert.Equal(2, handler.Count);

        handler.Complete(0, Analysis(100m));
        await Drain(cut);

        Assert.Equal(200m, cut.Instance.Model?.AnnualFee);
        Assert.Empty(cut.FindAll("[data-testid='fee-drag-error']"));
        _snapshots.Verify(x => x.SetAsync(_key, It.Is<FeeDragSnapshot>(s => s.Model.AnnualFee == 100m)), Times.Never);
        _snapshots.Verify(x => x.SetAsync(_key, It.Is<FeeDragSnapshot>(s => s.Model.AnnualFee == 200m && s.AsOfDate == secondDate)), Times.Once);
    }

    [Fact]
    public async Task HydratesBeforeFetchCompletes_AndFetchesOnEveryVisit()
    {
        Stored(100m);
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());

        var first = Render(context);
        first.WaitForAssertion(() => Assert.Equal(100m, first.Instance.Model?.AnnualFee), _timeout);
        Assert.Equal(1, handler.Count);
        Assert.NotNull(first.Find("[data-testid='fee-drag-annual-fee']"));
        Assert.Empty(first.FindAll("[data-testid='fee-drag-loading']"));
        Assert.Contains("PLN", first.Find("[data-testid='fee-drag-annual-fee']").TextContent);

        handler.Complete(0, Analysis(100m));
        await Drain(first);
        first.Dispose();

        var second = Render(context);
        second.WaitForAssertion(() => Assert.Equal(2, handler.Count), _timeout);
        Assert.Equal(100m, second.Instance.Model?.AnnualFee);
        handler.Complete(1, Analysis(100m));
        await Drain(second);
    }

    [Fact]
    public async Task OlderSnapshotWithoutPriceFlag_ShowsKnownFeeWhileRefreshing()
    {
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<FeeDragSnapshot>("""
            {"UserId":1,"AsOfDate":"2026-09-15","Model":{"AnnualFee":20,"MissingAfterYears":4154.86,
            "Funds":[{"ListingId":1,"Ticker":"OLD","Name":"Stored fund","ExpenseRatio":0.002,"AnnualFee":20}]}}
            """)!;
        snapshot.CurrencyId = DefaultCurrency.PLN.Id;
        _snapshots.Setup(x => x.GetAsync<FeeDragSnapshot>(_key)).ReturnsAsync(snapshot);
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());

        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Contains("Stored fund", cut.Find("[data-testid='fee-drag-fund']").TextContent), _timeout);
        Assert.Contains("20.00", cut.Find("[data-testid='fee-drag-annual-fee']").TextContent);
        Assert.DoesNotContain("Price missing", cut.Markup);
        handler.Complete(0, Analysis(20m));
        await Drain(cut);
    }

    [Fact]
    public async Task EqualAnalysis_DoesNotWrite()
    {
        Stored(100m);
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);
        Assert.Contains("assumedAnnualReturnRate=0.07", handler.Requests[0]);

        handler.Complete(0, Analysis(100m));
        await Drain(cut);

        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<FeeDragSnapshot>()), Times.Never);
    }

    [Fact]
    public async Task ChangedAnalysis_RepaintsAndWritesWithKeyAndAsOfDate()
    {
        Stored(100m);
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        var fresh = Analysis(300m);
        handler.Complete(0, fresh);
        cut.WaitForAssertion(() => Assert.Equal(300m, cut.Instance.Model?.AnnualFee), _timeout);
        await Drain(cut);

        _snapshots.Verify(x => x.SetAsync(_key, It.Is<FeeDragSnapshot>(s =>
            s.UserId == 1 && s.CurrencyId == DefaultCurrency.PLN.Id && s.AsOfDate == _asOf
            && s.Model.AnnualFee == 300m && s.Model.Funds.Count == 1)), Times.Once);
    }

    [Fact]
    public async Task NoEtfSuccess_ClearsToEmptyStateAndWrites()
    {
        Stored(100m);
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        handler.Complete(0, new FeeDragAnalysisResult());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='fee-drag-empty']")), _timeout);
        await Drain(cut);

        _snapshots.Verify(x => x.SetAsync(_key, It.Is<FeeDragSnapshot>(s => s.Model.Funds.Count == 0)), Times.Once);
    }

    [Fact]
    public async Task NullBody_KeepsStoredSnapshot()
    {
        Stored(100m);
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        handler.CompleteNull(0);
        await Drain(cut);

        Assert.Equal(100m, cut.Instance.Model?.AnnualFee);
        Assert.Empty(cut.FindAll("[data-testid='fee-drag-error']"));
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<FeeDragSnapshot>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRefresh_PreservesSnapshotOrShowsBlockingError(bool stored)
    {
        if (stored)
            Stored(100m);
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        handler.Fail(0);
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[data-testid='fee-drag-loading']"));
            Assert.Equal(!stored, cut.FindAll("[data-testid='fee-drag-error']").Count == 1);
        }, _timeout);

        if (stored)
            Assert.Equal(100m, cut.Instance.Model?.AnnualFee);
        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<FeeDragSnapshot>()), Times.Never);
    }

    [Theory]
    [InlineData(2, 0, 0)]
    [InlineData(1, 5, 0)]
    [InlineData(1, 0, 1)]
    public async Task SnapshotForDifferentUserCurrencyOrDay_IsNotPainted(int userId, int currencyId, int dayOffset)
    {
        _snapshots.Setup(x => x.GetAsync<FeeDragSnapshot>(_key)).ReturnsAsync(new FeeDragSnapshot
        {
            UserId = userId,
            CurrencyId = currencyId == 0 ? DefaultCurrency.PLN.Id : currencyId,
            AsOfDate = _asOf.AddDays(dayOffset),
            Model = FeeDragCardModel.From(Analysis(100m)),
        });
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        Assert.Null(cut.Instance.Model);
        Assert.NotEmpty(cut.FindAll("[data-testid='fee-drag-loading']"));
        handler.Complete(0, Analysis(200m));
        cut.WaitForAssertion(() => Assert.Equal(200m, cut.Instance.Model?.AnnualFee), _timeout);
        await Drain(cut);
    }

    [Fact]
    public async Task StorageReadFailure_StillFetchesAndRenders()
    {
        _snapshots.Setup(x => x.GetAsync<FeeDragSnapshot>(_key)).ThrowsAsync(new InvalidOperationException());
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        handler.Complete(0, Analysis(200m));
        cut.WaitForAssertion(() => Assert.Equal(200m, cut.Instance.Model?.AnnualFee), _timeout);
        _snapshots.Verify(x => x.RemoveAsync(_key), Times.Once);
        await Drain(cut);
    }

    [Fact]
    public async Task StorageWriteFailure_KeepsFreshAnalysis()
    {
        _snapshots.Setup(x => x.SetAsync(It.IsAny<string>(), It.IsAny<FeeDragSnapshot>())).ThrowsAsync(new InvalidOperationException());
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        handler.Complete(0, Analysis(200m));
        cut.WaitForAssertion(() => Assert.Equal(200m, cut.Instance.Model?.AnnualFee), _timeout);
        await Drain(cut);
        Assert.Empty(cut.FindAll("[data-testid='fee-drag-error']"));
    }

    [Fact]
    public async Task DisposeMidFlight_DoesNotWrite()
    {
        var handler = new FeeDragHandler();
        await using var context = CreateContext(handler, User());
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);

        cut.Instance.Dispose();
        handler.Complete(0, Analysis(200m));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<FeeDragSnapshot>()), Times.Never);
    }

    private void Stored(decimal annualFeeCost) =>
        _snapshots.Setup(x => x.GetAsync<FeeDragSnapshot>(_key)).ReturnsAsync(new FeeDragSnapshot
        {
            UserId = 1,
            CurrencyId = DefaultCurrency.PLN.Id,
            AsOfDate = _asOf.AddHours(5),
            Model = FeeDragCardModel.From(Analysis(annualFeeCost)),
            FetchedAtUtc = _asOf.AddYears(-1),
        });

    private static FeeDragAnalysisResult Analysis(decimal annualFeeCost) => new()
    {
        TotalHoldingsValue = 10_000m,
        AnnualFeeCost = annualFeeCost,
        WeightedExpenseRatio = 0.002m,
        TotalHoldingsCount = 1,
        Holdings = [new FeeDragHolding { ListingId = 1, Ticker = "VWCE", Name = "World", Value = 10_000m, ExpenseRatio = 0.002m, AnnualFeeCost = annualFeeCost }],
    };

    private static FeeDragHolding Holding(long id, string name, decimal? value, decimal? ratio) => new()
    {
        ListingId = id,
        Ticker = name,
        Name = name,
        Value = value,
        ExpenseRatio = ratio,
        AnnualFeeCost = (value ?? 0m) * (ratio ?? 0m),
    };

    private async Task<IRenderedComponent<FeeDragCard>> RenderAnalysis(FeeDragAnalysisResult analysis)
    {
        var handler = new FeeDragHandler();
        var context = CreateContext(handler, User());
        _contexts.Add(context);
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Equal(1, handler.Count), _timeout);
        handler.Complete(0, analysis);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='fee-drag-fund']")), _timeout);
        await Drain(cut);
        return cut;
    }

    private static UserSession User(int userId = 1) => new()
    {
        UserId = userId,
        UserName = "tester",
        Password = string.Empty,
        UserRole = UserRole.User,
    };

    private static IRenderedComponent<FeeDragCard> Render(BunitContext context) =>
        context.Render<FeeDragCard>(parameters => parameters.Add(component => component.AsOfDate, _asOf));

    private static Task Drain(IRenderedComponent<FeeDragCard> cut) => cut.InvokeAsync(async () => await Task.Delay(50, Xunit.TestContext.Current.CancellationToken));

    private BunitContext CreateContext(HttpMessageHandler handler, UserSession? user = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();

        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);

        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(user);
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(
            new SnapshotRefreshCoordinator(_snapshots.Object, NullLogger<SnapshotRefreshCoordinator>.Instance));
        context.Services.AddSingleton(new AssetsHttpClient(new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost/"),
        }));

        return context;
    }

    private sealed class FeeDragHandler : HttpMessageHandler
    {
        private readonly object _lock = new();
        private readonly List<TaskCompletionSource<HttpResponseMessage>> _responses = [];
        private readonly List<string> _requests = [];

        public int Count
        {
            get { lock (_lock) return _responses.Count; }
        }

        public IReadOnlyList<string> Requests
        {
            get { lock (_lock) return [.. _requests]; }
        }

        public void Complete(int index, FeeDragAnalysisResult analysis) =>
            Respond(index, new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(analysis) });

        public void CompleteNull(int index) =>
            Respond(index, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null", System.Text.Encoding.UTF8, "application/json") });

        public void Fail(int index) => Respond(index, new HttpResponseMessage(HttpStatusCode.InternalServerError));

        private void Respond(int index, HttpResponseMessage response)
        {
            TaskCompletionSource<HttpResponseMessage> source;
            lock (_lock) source = _responses[index];
            source.TrySetResult(response);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                _responses.Add(response);
                _requests.Add(request.RequestUri!.ToString());
            }

            return response.Task;
        }
    }
}