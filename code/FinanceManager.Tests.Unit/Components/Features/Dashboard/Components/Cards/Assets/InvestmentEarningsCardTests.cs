using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards.Assets;

[Trait("Category", "Unit")]
public class InvestmentEarningsCardTests
{
    private const string _key = "investment-earnings:v1:1:0";
    private const string _total = "[data-testid=investment-earnings-total]";
    private const string _return = "[data-testid=investment-earnings-return]";
    private const string _row = "[data-testid=investment-earnings-row]";
    private const string _reasons = "[data-testid=investment-earnings-reasons]";
    private const string _message = "[data-testid=investment-earnings-message]";
    private static readonly DateTime _start = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddDays(30);

    // bUnit's 1s default can starve on a loaded CI agent.
    private static readonly TimeSpan _waitTimeout = TimeSpan.FromSeconds(30);

    private static readonly PortfolioReturnAttributionResult _twoRows = PortfolioReturnAttributionResult.Available(
        [new(1, false, "Sold shares", -500m, -20m, -5m, 0m), new(2, false, "World fund", 900m, 90m, -3m, 13m)], _start, _end);

    [Fact]
    public async Task ShowsEveryInvestmentBestFirst_AndTheReasonsOfAllOfThem()
    {
        await using var context = CreateContext(new Handler(_ => Ok(_twoRows)));
        var cut = Render(context);
        WaitForTotal(cut, "+75.00 PLN");

        Assert.Equal("What you earned", cut.Find("h2").TextContent);
        Assert.Equal("+1.50% in 31 days", Text(cut.Find(_return)));
        Assert.Equal(["World fund +100.00", "Sold shares -25.00"], cut.FindAll(_row).Select(Text));
        Assert.Equal("All investments You paid in 400.00 Prices and interest +70.00 Exchange rates +13.00 Trading fees -8.00", Text(cut.Find(_reasons)));
        // One scale: a loss of 25 and a gain of 100 share the width, with zero after the first fifth.
        Assert.Contains("--zero:20%", cut.Find("[role=group]").GetAttribute("style"));
        Assert.Equal(["left:20%;width:80%", "left:0%;width:20%"], cut.FindAll($"{_row} i").Select(bar => bar.GetAttribute("style")));
    }

    [Fact]
    public async Task ChoosingARow_ChangesOnlyTheReasons_AndChoosingItAgainShowsAll()
    {
        await using var context = CreateContext(new Handler(_ => Ok(_twoRows)));
        var cut = Render(context);
        WaitForTotal(cut, "+75.00 PLN");
        var rows = cut.FindAll(_row).Select(Text).ToList();

        cut.FindAll(_row)[1].Click();

        Assert.Equal("Sold shares You took out 500.00 Prices and interest -20.00 Exchange rates 0.00 Trading fees -5.00", Text(cut.Find(_reasons)));
        Assert.Equal(["false", "true"], cut.FindAll(_row).Select(row => row.GetAttribute("aria-pressed")));
        Assert.Equal(rows, cut.FindAll(_row).Select(Text));
        Assert.Equal("+75.00 PLN", Text(cut.Find(_total)));

        cut.FindAll(_row)[1].Click();

        Assert.StartsWith("All investments", Text(cut.Find(_reasons)));
        Assert.All(cut.FindAll(_row), row => Assert.Equal("false", row.GetAttribute("aria-pressed")));
    }

    [Fact]
    public async Task ALoss_IsCalledALoss()
    {
        await using var context = CreateContext(new Handler(_ => Ok(Earned(-12m))));
        var cut = Render(context);
        WaitForTotal(cut, "-12.00 PLN");

        Assert.Equal("What you lost", cut.Find("h2").TextContent);
    }

    [Theory]
    [InlineData(180, "+1.50% in 181 days · +4.00% a year", 1)]
    [InlineData(179, "+1.50% in 180 days", 0)]
    public async Task YearlyReturn_IsLoadedAndShownOnlyForALongRange(int daysAfterStart, string expected, int yearlyRequests)
    {
        var end = _start.AddDays(daysAfterStart);
        var handler = new Handler(_ => Ok(PortfolioReturnAttributionResult.Available(_twoRows.Rows, _start, end)));
        await using var context = CreateContext(handler);
        var cut = Render(context, end);
        WaitForTotal(cut, "+75.00 PLN");

        Assert.Equal(expected, Text(cut.Find(_return)));
        Assert.Equal(yearlyRequests, handler.Requests.Count(path => path.Contains("GetMoneyWeightedReturn", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("never invested", "No investments yet")]
    [InlineData("before the first purchase", "No investments in these dates")]
    [InlineData("unavailable", "Not available for these dates")]
    [InlineData("no rows", "No investments in these dates")]
    public async Task WithoutEarnings_SaysWhy(string answer, string expected)
    {
        await using var context = CreateContext(new Handler(_ => Ok(answer switch
        {
            // A day ahead, so midnight during the test cannot make it a past day.
            "never invested" => PortfolioReturnAttributionResult.InsufficientData(_start, DateTime.UtcNow.Date.AddDays(1)),
            "before the first purchase" => PortfolioReturnAttributionResult.InsufficientData(_start.AddYears(-10), _end.AddYears(-10)),
            "unavailable" => PortfolioReturnAttributionResult.Unavailable(_start, _end),
            _ => PortfolioReturnAttributionResult.Available([], _start, _end),
        })));
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains(expected, Text(cut.Find(_message))), _waitTimeout);
        Assert.Empty(cut.FindAll(_total));
    }

    [Fact]
    public async Task FailedReturns_StillShowTheEarnings()
    {
        var end = _start.AddDays(364);
        await using var context = CreateContext(new Handler(
            _ => Ok(PortfolioReturnAttributionResult.Available(_twoRows.Rows, _start, end)), returnsFail: true));
        var cut = Render(context, end);
        WaitForTotal(cut, "+75.00 PLN");

        Assert.Equal("in 365 days", Text(cut.Find(_return)));
        Assert.Equal(2, cut.FindAll(_row).Count);
        Assert.Empty(cut.FindAll(_message));
    }

    [Fact]
    public async Task ChosenInvestmentMissingAfterARefresh_ShowsAllInvestments()
    {
        await using var context = CreateContext(new Handler(request => Ok(request == 1 ? _twoRows : Earned(250m))));
        var cut = Render(context);
        WaitForTotal(cut, "+75.00 PLN");
        cut.FindAll(_row)[0].Click();
        Assert.StartsWith("World fund", Text(cut.Find(_reasons)));

        cut.Render(parameters => parameters.Add(card => card.StartDateTime, _start.AddDays(3)));

        WaitForTotal(cut, "+250.00 PLN");
        Assert.StartsWith("All investments", Text(cut.Find(_reasons)));
    }

    [Fact]
    public async Task FailedFirstLoad_OffersRetry()
    {
        await using var context = CreateContext(new Handler(request => request == 1 ? Failed() : Ok(_twoRows)));
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Contains("This card did not load.", Text(cut.Find(_message))), _waitTimeout);

        await cut.InvokeAsync(() => cut.Find($"{_message} button").Click());

        WaitForTotal(cut, "+75.00 PLN");
        Assert.Empty(cut.FindAll(_message));
    }

    [Fact]
    public async Task LaterVisit_PaintsTheSavedCardAtOnce_ThenRefreshesAndSavesOnlyChanges()
    {
        var snapshots = new JsonSnapshotService();
        await using (var first = CreateContext(new Handler(_ => Ok(Earned(150m))), snapshots))
        {
            var cut = Render(first);
            WaitForTotal(cut, "+150.00 PLN");
            cut.WaitForAssertion(() => Assert.Equal(1, snapshots.WritesFor(_key)), _waitTimeout);
        }

        var answer = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var second = CreateContext(new Handler(_ => answer.Task), snapshots);
        var visit = Render(second);
        WaitForTotal(visit, "+150.00 PLN");
        Assert.Equal(1, snapshots.WritesFor(_key));

        Assert.Empty(visit.FindAll("[data-testid=missing-bond-rates]"));
        answer.SetResult(await Ok(Earned(250m) with { MissingBonds = ["Missing rate"] }));

        WaitForTotal(visit, "+250.00 PLN");
        Assert.Contains("No usable rate for Missing rate", visit.Find("[data-testid=missing-bond-rates]").TextContent);
        visit.WaitForAssertion(() => Assert.Equal(2, snapshots.WritesFor(_key)), _waitTimeout);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("currency")]
    [InlineData("range")]
    public async Task SnapshotOfAnotherScope_IsNotPainted(string mismatch)
    {
        var snapshots = new JsonSnapshotService();
        await snapshots.SetAsync(_key, new InvestmentEarningsCardSnapshot
        {
            UserId = mismatch == "user" ? 2 : 1,
            CurrencyId = mismatch == "currency" ? 99 : DefaultCurrency.PLN.Id,
            StartDateTime = mismatch == "range" ? _start.AddDays(-1) : _start,
            EndDateTime = _end,
            Model = InvestmentEarningsCardModel.FromResults(Earned(150m), PeriodReturn(), null),
        });
        var answer = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(_ => answer.Task);
        await using var context = CreateContext(handler, snapshots);
        var cut = Render(context);
        // The snapshot is read before the request starts, so it would be on screen by now.
        await handler.Started.WaitAsync(_waitTimeout, Xunit.TestContext.Current.CancellationToken);
        Assert.Empty(cut.FindAll(_total));

        answer.SetResult(await Ok(Earned(250m)));

        WaitForTotal(cut, "+250.00 PLN");
    }

    [Fact]
    public async Task SlowerAnswerForAnEarlierRange_IsIgnored()
    {
        var slow = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(request => request == 1 ? slow.Task : Ok(Earned(250m)));
        var snapshots = new JsonSnapshotService();
        await using var context = CreateContext(handler, snapshots);
        var cut = Render(context);
        await handler.Started.WaitAsync(_waitTimeout, Xunit.TestContext.Current.CancellationToken);
        cut.Render(parameters => parameters.Add(card => card.StartDateTime, _start.AddDays(3)));
        WaitForTotal(cut, "+250.00 PLN");

        slow.SetResult(await Ok(Earned(150m)));
        // The first run paints and saves before it ends, so a wrong one would show by then.
        var coordinator = (TrackingCoordinator)context.Services.GetRequiredService<ISnapshotRefreshCoordinator>();
        Assert.True(coordinator.Runs.TryPeek(out var firstRun));
        await firstRun.WaitAsync(_waitTimeout, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal("+250.00 PLN", Text(cut.Find(_total)));
        Assert.Equal(1, snapshots.WritesFor(_key));
    }

    private static void WaitForTotal(IRenderedComponent<InvestmentEarningsCardContainer> cut, string expected) =>
        cut.WaitForAssertion(() => Assert.Equal(expected, Text(cut.Find(_total))), _waitTimeout);

    // Words as a reader sees them: every element and line break is one space.
    private static string Text(IElement element) =>
        string.Join(' ', element.Descendants<IText>().SelectMany(text => text.Data.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

    private static PortfolioReturnAttributionResult Earned(decimal amount) =>
        PortfolioReturnAttributionResult.Available([new(1, false, "World fund", 0m, amount, 0m, 0m)], _start, _end);

    private static TimeWeightedReturnResult PeriodReturn() => new(0.015m, TimeWeightedReturnStatus.Available, _start, _end);

    private static Task<HttpResponseMessage> Ok<T>(T value) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(value) });

    private static Task<HttpResponseMessage> Failed() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

    private static IRenderedComponent<InvestmentEarningsCardContainer> Render(BunitContext context, DateTime? end = null) =>
        context.Render<InvestmentEarningsCardContainer>(parameters => parameters
            .Add(card => card.StartDateTime, _start).Add(card => card.EndDateTime, end ?? _end));

    private static BunitContext CreateContext(Handler handler, ISnapshotService? snapshots = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession
        {
            UserId = 1,
            UserName = "tester",
            Password = string.Empty,
            UserRole = UserRole.User,
        });
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(new TrackingCoordinator(snapshots ?? new JsonSnapshotService()));
        context.Services.AddSingleton(new AssetsHttpClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton<AssetsPageCardsRequestCoordinator>();
        return context;
    }

    /// <summary>Keeps the task of every run, in the order they started.</summary>
    private sealed class TrackingCoordinator(ISnapshotService snapshots) : ISnapshotRefreshCoordinator
    {
        private readonly SnapshotRefreshCoordinator _inner = new(snapshots, NullLogger<SnapshotRefreshCoordinator>.Instance);

        public ConcurrentQueue<Task> Runs { get; } = [];

        public Task<SnapshotRefreshResult<TModel>> RunAsync<TSnapshot, TModel>(SnapshotRefreshRequest<TSnapshot, TModel> request)
            where TSnapshot : SnapshotBase
            where TModel : class
        {
            var run = _inner.RunAsync(request);
            Runs.Enqueue(run);
            return run;
        }
    }

    /// <summary>Answers attribution requests, counted from 1, with the given function and the two returns at once.</summary>
    private sealed class Handler(Func<int, Task<HttpResponseMessage>> answerAttribution, bool returnsFail = false) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _attributionRequests;

        public ConcurrentQueue<string> Requests { get; } = [];
        public Task Started => _started.Task;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Enqueue(path);
            if (returnsFail && path.Contains("WeightedReturn", StringComparison.Ordinal)) return Failed();
            if (path.Contains("GetTimeWeightedReturn", StringComparison.Ordinal)) return Ok(PeriodReturn());
            if (path.Contains("GetMoneyWeightedReturn", StringComparison.Ordinal))
                return Ok(new MoneyWeightedReturnResult(0.04m, MoneyWeightedReturnStatus.Available, _start, _end));

            var answer = answerAttribution(Interlocked.Increment(ref _attributionRequests));
            _started.TrySetResult();
            return answer;
        }
    }
}