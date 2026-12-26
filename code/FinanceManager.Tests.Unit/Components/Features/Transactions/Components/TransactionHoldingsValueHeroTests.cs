using Bunit;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Features.Transactions.Insights;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components;

public sealed class TransactionHoldingsValueHeroTests
{
    private const string _key = "transactions-holdings-value:v3:7:Investment";
    private const string _chart = "[data-testid='transaction-holdings-value-chart']";
    private static readonly DateTime _start = new(2026, 9, 7, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddMonths(3);

    [Fact]
    public async Task Failure_RetryAndTransactionChangeEachFetchAgain()
    {
        var calls = 0;
        var backend = new Backend(() => ++calls == 1 ? Fail() : Ok(calls * 100));
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("Couldn't load investment value.", cut.Markup));
        cut.Find("button").Click();
        cut.WaitForAssertion(() => Assert.Contains("200.00 USD", cut.Markup));

        await cut.InvokeAsync(context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() => Assert.Contains("300.00 USD", cut.Markup));
    }

    [Fact]
    public async Task LoadingFailureAndEmpty_FillTheSameFrameAsTheChart()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        var backend = new Backend(() => ++calls switch
        {
            1 => pending.Task,
            2 => Respond(new TransactionHoldingsValueDto([], [], null)),
            _ => Ok(200),
        });
        await using var context = CreateContext(backend);
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='balance-hero-frame'] .fm-hero-chart-space .mud-skeleton")));

        pending.SetResult(await Fail());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='balance-hero-frame'] [data-testid='balance-hero-error']")));

        cut.Find("button").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='balance-hero-frame'] [data-testid='transaction-holdings-value-empty']")));

        await cut.InvokeAsync(context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($"[data-testid='balance-hero-frame'] {_chart}")));
    }

    [Fact]
    public async Task OneCurrency_ShowsValueAppreciationAndChartForTheSelectedKind()
    {
        var backend = new Backend(() => Ok(1_100));
        await using var context = CreateContext(backend);
        var cut = context.Render<TransactionHoldingsValueHero>(p => p.Add(x => x.UserId, 7).Add(x => x.Kind, TransactionKind.Bond)
            .Add(x => x.Start, _start).Add(x => x.End, _end));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(_chart)));
        Assert.Contains("Bonds value", cut.Markup);
        Assert.Contains("1,100.00 USD", cut.Markup);
        // Asset appreciation: 1,100 value against 1,000 capital.
        Assert.Contains("+100.00 USD · +10.0%", cut.Find("[data-testid='transaction-holdings-value-gain']").TextContent);
        Assert.Contains("kinds=Bond", backend.Requests.Single());
    }

    [Fact]
    public async Task SeveralCurrencies_SwitchTheChartWithATabPerCurrency()
    {
        var backend = new Backend(() => Ok(1_100, several: true));
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[role=tab]").Count));
        Assert.Contains("50.00 EUR", cut.Find("[role=tab][aria-selected=true]").TextContent);
        Assert.Contains("+10.00 · +25.0%", cut.Find("[role=tab][aria-selected=true]").TextContent);
        Assert.Equal("EUR", cut.FindComponent<TransactionHoldingsValueChart>().Instance.Currency);

        await cut.InvokeAsync(() => cut.FindAll("[role=tab]")[1].ClickAsync(new()));

        Assert.Contains("1,100.00 USD", cut.Find("[role=tab][aria-selected=true]").TextContent);
        Assert.Equal("USD", cut.FindComponent<TransactionHoldingsValueChart>().Instance.Currency);
        Assert.Single(backend.Requests);
    }

    [Fact]
    public async Task CurrencySoldOutDuringTheRange_HasATabButIsNotSelectedFirst()
    {
        var backend = new Backend(() => Respond(new TransactionHoldingsValueDto([new("EUR", 0, 0, 0, 0, 0), new("USD", 1_000, 1_100, 1, 0, 0)],
            [new("EUR", [new(_start, 50, 40, null), new(_end, 0, 0, null)]), new("USD", [new(_start, 1_000, 1_000, null)])], null)));
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("USD", cut.Find("[role=tab][aria-selected=true]").TextContent));
        Assert.Contains("Nothing held now", cut.Find("[role=tab][aria-selected=false]").TextContent);

        await cut.InvokeAsync(() => cut.Find("[role=tab][aria-selected=false]").ClickAsync(new()));

        Assert.Equal("EUR", cut.FindComponent<TransactionHoldingsValueChart>().Instance.Currency);
    }

    [Fact]
    public async Task PositionsWithoutPrices_SayWhyThereIsNoChart()
    {
        var backend = new Backend(() => Respond(new TransactionHoldingsValueDto([new("PLN", 0, 0, 0, 1, 0)], [], null)));
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Equal("No prices to chart in PLN yet.",
            cut.Find("[data-testid='transaction-holdings-value-no-chart']").TextContent));
        Assert.Empty(cut.FindAll(_chart));
    }

    [Fact]
    public async Task BenchmarkWithoutPoints_SaysWhy()
    {
        var backend = new Backend(() => Respond(new TransactionHoldingsValueDto([new("USD", 1_000, 1_100, 1, 0, 0)],
            [new("USD", [new(_start, 1_000, 1_000, null), new(_end, 1_100, 1_000, null)], "Too short.")], "Capital + inflation")));
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(_chart)));
        Assert.Equal("Too short.", cut.Find("[data-testid='transaction-holdings-value-benchmark-unavailable']").TextContent);
        Assert.Empty(cut.FindAll("[data-testid='transaction-holdings-value-no-chart']"));
    }

    [Fact]
    public async Task NothingHeld_SaysSo()
    {
        var backend = new Backend(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new TransactionHoldingsValueDto([], [], null)),
        }));
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Equal("No investments held in this range.",
            cut.Find("[data-testid='transaction-holdings-value-empty']").TextContent));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OtherKindOrPreChangeSnapshot_IsNeverPainted(bool otherKind)
    {
        var backend = new Backend(Fail);
        var snapshotTime = DateTime.UtcNow.AddMinutes(-2);
        backend.Snapshots.Stored[_key] = new TransactionHoldingsValueSnapshot
        {
            UserId = 7,
            Scope = otherKind ? "Bond:2026-09-07:2026-12-07:" : "Investment:2026-09-07:2026-12-07:",
            Value = Value(900),
            FetchedAtUtc = snapshotTime,
        };
        if (!otherKind)
            backend.Snapshots.Stored["transactions-changed-at:v1:7"] = new TransactionsChangeMarker { ChangedAtUtc = snapshotTime.AddMinutes(1) };
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("Retry", cut.Markup));
        Assert.DoesNotContain("900.00 USD", cut.Markup);
    }

    [Fact]
    public async Task ChangeRecordedWhileSnapshotIsRead_IsNeverPainted()
    {
        var backend = new Backend(Fail);
        var changedAt = DateTime.UtcNow;
        backend.Snapshots.Stored[_key] = new TransactionHoldingsValueSnapshot
        {
            UserId = 7,
            Scope = "Investment:2026-09-07:2026-12-07:",
            Value = Value(900),
            FetchedAtUtc = changedAt.AddMinutes(-1),
        };
        // Another tab commits a transaction while this tab's snapshot read is pending.
        backend.Snapshots.OnRead = key =>
        {
            if (key == _key)
                backend.Snapshots.Stored["transactions-changed-at:v1:7"] = new TransactionsChangeMarker { ChangedAtUtc = changedAt };
        };
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("Couldn't load investment value.", cut.Markup));
        Assert.DoesNotContain("900.00 USD", cut.Markup);
    }

    [Fact]
    public async Task MatchingSnapshot_PaintsBeforeTheRefreshArrives()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var backend = new Backend(() => pending.Task);
        backend.Snapshots.Stored[_key] = new TransactionHoldingsValueSnapshot
        {
            UserId = 7,
            Scope = "Investment:2026-09-07:2026-12-07:",
            Value = Value(900),
        };
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("900.00 USD", cut.Markup));
        pending.SetResult(await Ok(1_200));
        cut.WaitForAssertion(() => Assert.Contains("1,200.00 USD", cut.Markup));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherRange_KeepsThePreviousValuesAsStale_UntilTheNewOnesArriveOrFail(bool succeeds)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        var backend = new Backend(() => ++calls == 1 ? Ok(200) : pending.Task);
        await using var context = CreateContext(backend);
        var cut = Render(context);
        cut.WaitForAssertion(() => Assert.Contains("200.00 USD", cut.Markup));
        Assert.Empty(cut.FindAll(".fm-stale"));

        cut.Render(parameters => parameters.Add(p => p.Start, _start.AddDays(-1)));

        cut.WaitForAssertion(() => Assert.Contains("200.00 USD", cut.Find(".fm-stale[aria-busy=true]").TextContent));
        pending.SetResult(await (succeeds ? Ok(300) : Fail()));
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll(".fm-stale"));
            Assert.DoesNotContain("200.00 USD", cut.Markup);
            Assert.Contains(succeeds ? "300.00 USD" : "Couldn't load", cut.Markup);
        });
    }

    private static IRenderedComponent<TransactionHoldingsValueHero> Render(BunitContext context) =>
        context.Render<TransactionHoldingsValueHero>(p => p.Add(x => x.UserId, 7).Add(x => x.Kind, TransactionKind.Investment)
            .Add(x => x.Start, _start).Add(x => x.End, _end));

    private static BunitContext CreateContext(Backend backend)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        context.Services.AddSingleton(new TransactionLogHttpClient(new HttpClient(backend) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton<ISnapshotService>(backend.Snapshots);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator, SnapshotRefreshCoordinator>();
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        context.Services.AddSingleton(Mock.Of<ILoginService>());
        context.Services.AddSingleton<TransactionsSnapshotStore>();
        return context;
    }

    private static Task<HttpResponseMessage> Respond(TransactionHoldingsValueDto value) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(value) });

    private static Task<HttpResponseMessage> Fail() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

    private static Task<HttpResponseMessage> Ok(decimal value, bool several = false) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Value(value, several)) });

    private static TransactionHoldingsValueDto Value(decimal value, bool several = false)
    {
        AssetAppreciationGroupDto usd = new("USD", 1_000, value, 1, 0, 0);
        HoldingsValueSeriesDto usdSeries = new("USD", [new(_start, 1_000, 1_000, 1_000), new(_end, value, 1_000, 1_050)]);
        return several
            ? new([new("EUR", 40, 50, 1, 0, 0), usd], [new("EUR", [new(_start, 40, 40, 40), new(_end, 50, 40, 42)]), usdSeries], "Capital + inflation")
            : new([usd], [usdSeries], "Capital + inflation");
    }

    private sealed class Backend(Func<Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public TransactionsInsightsTests.SnapshotStore Snapshots { get; } = new();
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return respond();
        }
    }
}