using Bunit;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Features.Transactions.Insights;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components;

public sealed class TransactionCashBalanceHeroTests
{
    private const string _key = "transactions-cash-balance:v1:7";
    private const string _chart = "[data-testid='transaction-cash-balance-chart']";
    private static readonly DateTime _start = new(2026, 9, 7, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddMonths(3);

    [Fact]
    public async Task Failure_RetryAndTransactionChangeEachFetchAgain()
    {
        var calls = 0;
        var backend = new Backend(() => ++calls == 1 ? Fail() : Ok(calls * 100));
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("Retry", cut.Markup));
        cut.Find("button").Click();
        cut.WaitForAssertion(() => Assert.Contains("200.00 PLN", cut.Markup));

        await cut.InvokeAsync(context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() => Assert.Contains("300.00 PLN", cut.Markup));
    }

    [Fact]
    public async Task OneCurrencyChangingToSeveral_LoadsOneChartAndKeepsTheChosenTabOnRefresh()
    {
        var calls = 0;
        var backend = new Backend(() => ++calls switch
        {
            2 or 5 or 7 => Ok(200, several: true),
            8 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
            4 or 6 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new TransactionCashBalanceDto([new("USD", 20, 0, 0)],
                    [new(_start, 10), new(_end, 20)]))
            }),
            _ => Ok(200)
        });
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(_chart)));
        cut.Render(parameters => parameters.Add(p => p.Currencies, new[] { "PLN", "USD" }));
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, cut.FindAll("[role=tab]").Count);
            Assert.Contains("PLN", cut.Find("[role=tab][aria-selected=true]").TextContent);
            Assert.Contains("in PLN", cut.Find(_chart).GetAttribute("aria-label"));
            Assert.Contains("currencies=PLN", backend.Requests[2]);
            Assert.DoesNotContain("USD", backend.Requests[2]);
        });

        cut.Find("[role=tab][aria-selected=true]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowRight" });
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("20.00 USD", cut.Find("[role=tab][aria-selected=true]").TextContent);
            Assert.Equal("-1", cut.Find("[role=tab][aria-selected=false]").GetAttribute("tabindex"));
            Assert.Contains("in USD", cut.Find(_chart).GetAttribute("aria-label"));
            Assert.Contains("currencies=USD", backend.Requests[3]);
            Assert.DoesNotContain("PLN", backend.Requests[3]);
        });

        await cut.InvokeAsync(context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(6, backend.Requests.Count);
            Assert.Contains("currencies=USD", backend.Requests[5]);
            Assert.Contains("in USD", cut.Find(_chart).GetAttribute("aria-label"));
        });

        // Fresh totals must not stand beside the chart from before the change.
        await cut.InvokeAsync(context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(8, backend.Requests.Count);
            Assert.Contains("Couldn't load the USD balance chart.", cut.Markup);
            Assert.Empty(cut.FindAll(_chart));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadingAndFailure_FillTheSameFrameAsTheChart(bool isMobile)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        var backend = new Backend(() => ++calls == 1 ? pending.Task : Ok(200));
        await using var context = CreateContext(backend);
        var cut = context.Render<TransactionCashBalanceHero>(p => p.Add(x => x.UserId, 7).Add(x => x.IsMobile, isMobile)
            .Add(x => x.Start, _start).Add(x => x.End, _end));
        // Nothing is known about this owner yet, and the chart still has its room.
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='balance-hero-frame'] .fm-hero-chart-space .mud-skeleton")));
        var frame = cut.Find("[data-testid='balance-hero-frame']").ClassList.ToList();
        Assert.Equal(isMobile, frame.Contains("fm-hero-frame--mobile"));

        pending.SetResult(await Fail());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='balance-hero-frame'] [data-testid='balance-hero-error']")));
        Assert.Equal(frame, cut.Find("[data-testid='balance-hero-frame']").ClassList);

        cut.Find("button").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($"[data-testid='balance-hero-frame'] {_chart}")));
        Assert.Equal(frame, cut.Find("[data-testid='balance-hero-frame']").ClassList);
    }

    [Fact]
    public async Task NothingEverHeld_TakesNoSpace()
    {
        var backend = new Backend(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TransactionCashBalanceDto([], [])) }));
        await using var context = CreateContext(backend);
        var cut = context.Render<TransactionCashBalanceHero>(p => p.Add(x => x.UserId, 7).Add(x => x.Start, _start).Add(x => x.End, _end));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='balance-hero-frame']")));
    }

    [Fact]
    public async Task DifferentRangeSnapshot_ReservesChartSpaceWithoutPaintingItsBalance()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var backend = new Backend(() => pending.Task);
        backend.Snapshots.Stored[_key] = new TransactionCashBalanceSnapshot
        {
            UserId = 7,
            Scope = "2026-09-06:2026-12-07:",
            Balance = Balance(900, false),
        };
        await using var context = CreateContext(backend);
        var cut = context.Render<TransactionCashBalanceHero>(p => p.Add(x => x.UserId, 7)
            .Add(x => x.Start, _start).Add(x => x.End, _end));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='balance-hero-frame'] .fm-hero-chart-space .mud-skeleton")));
        Assert.DoesNotContain("900.00 PLN", cut.Markup);
        Assert.Empty(cut.FindAll(_chart));
        pending.SetResult(await Ok(200));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(_chart)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrongScopeOrPreChangeSnapshot_IsNeverPainted(bool wrongScope)
    {
        var backend = new Backend(Fail);
        var snapshotTime = DateTime.UtcNow.AddMinutes(-2);
        backend.Snapshots.Stored[_key] = new TransactionCashBalanceSnapshot
        {
            UserId = 7,
            Scope = wrongScope ? "2026-09-06:2026-12-07:PLN" : "2026-09-07:2026-12-07:PLN",
            Balance = Balance(900, false),
            FetchedAtUtc = snapshotTime,
        };
        if (!wrongScope)
            backend.Snapshots.Stored["transactions-changed-at:v1:7"] = new TransactionsChangeMarker { ChangedAtUtc = snapshotTime.AddMinutes(1) };
        await using var context = CreateContext(backend);
        var cut = Render(context);

        cut.WaitForAssertion(() => Assert.Contains("Retry", cut.Markup));
        Assert.DoesNotContain("900.00 PLN", cut.Markup);
    }

    [Fact]
    public async Task ChangeRecordedWhileSnapshotIsRead_IsNeverPainted()
    {
        var backend = new Backend(Fail);
        var changedAt = DateTime.UtcNow;
        backend.Snapshots.Stored[_key] = new TransactionCashBalanceSnapshot
        {
            UserId = 7,
            Scope = "2026-09-07:2026-12-07:PLN",
            Balance = Balance(900, false),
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

        cut.WaitForAssertion(() => Assert.Contains("Couldn't load cash balance.", cut.Markup));
        Assert.DoesNotContain("900.00 PLN", cut.Markup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupersededFetchOrWrite_KeepsNewerRetry(bool delayWrite)
    {
        var release = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var calls = 0;
        var backend = new Backend(async () =>
        {
            if (++calls != 1) return await Fail();
            if (!delayWrite)
            {
                entered.SetResult();
                await release.Task;
            }
            return await Ok(900);
        });
        if (delayWrite)
            backend.Snapshots.BeforeWrite = _ =>
            {
                entered.SetResult();
                return release.Task;
            };
        await using var context = CreateContext(backend);
        var cut = Render(context);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);

        cut.Render(parameters => parameters.Add(p => p.Start, _start.AddDays(-1)));
        cut.WaitForAssertion(() => Assert.Contains("Retry", cut.Markup));

        var written = delayWrite ? backend.Snapshots.NextWrite(_key) : Task.CompletedTask;
        await cut.InvokeAsync(release.SetResult);
        await written;
        await cut.InvokeAsync(() => { });
        Assert.Contains("Retry", cut.Markup);
        Assert.DoesNotContain("900.00 PLN", cut.Markup);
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
        cut.WaitForAssertion(() => Assert.Contains("200.00 PLN", cut.Markup));
        Assert.Empty(cut.FindAll(".fm-stale"));

        cut.Render(parameters => parameters.Add(p => p.Start, _start.AddDays(-1)));

        cut.WaitForAssertion(() => Assert.Contains("200.00 PLN", cut.Find(".fm-stale[aria-busy=true]").TextContent));
        pending.SetResult(await (succeeds ? Ok(300) : Fail()));
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll(".fm-stale"));
            Assert.DoesNotContain("200.00 PLN", cut.Markup);
            Assert.Contains(succeeds ? "300.00 PLN" : "Couldn't load", cut.Markup);
        });
    }

    private static IRenderedComponent<TransactionCashBalanceHero> Render(BunitContext context) =>
        context.Render<TransactionCashBalanceHero>(p => p.Add(x => x.UserId, 7).Add(x => x.Start, _start)
            .Add(x => x.End, _end).Add(x => x.Currencies, new[] { "PLN" }));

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

    private static Task<HttpResponseMessage> Fail() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

    private static Task<HttpResponseMessage> Ok(decimal value, bool several = false) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Balance(value, several)) });

    private static TransactionCashBalanceDto Balance(decimal value, bool several) => several
        ? new([new("PLN", value, 0, 0), new("USD", 20, 0, 0)], [])
        : new([new("PLN", value, 0, 0)], [new(_start, value), new(_end, value)]);

    private sealed class Backend(Func<Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public TransactionsInsightsTests.SnapshotStore Snapshots { get; } = new();

        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.Query);
            return respond();
        }
    }
}