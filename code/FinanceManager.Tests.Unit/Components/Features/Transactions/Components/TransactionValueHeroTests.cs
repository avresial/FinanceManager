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

public sealed class TransactionValueHeroTests
{
    private const string _key = "transactions-daily-values:v1:7";
    private const string _chart = "[data-testid='transaction-values-chart']";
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadingAndFailure_FillTheSameFrameAsTheChart(bool isMobile)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        var backend = new Backend(() => ++calls == 1 ? pending.Task : Ok(200));
        await using var context = CreateContext(backend);
        var cut = context.Render<TransactionValueHero>(p => p.Add(x => x.UserId, 7).Add(x => x.IsMobile, isMobile)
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
    public async Task NothingHeld_KeepsItsRoom_UnlessTheOwnerHasNothingAtAll()
    {
        var backend = new Backend(() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TransactionDailyValuesDto("PLN", [], [], new(_start.AddDays(-1), 0, 0, 0, 0), [new(_start, 0, 0, 0, 0)])) }));
        await using var context = CreateContext(backend);
        var cut = context.Render<TransactionValueHero>(p => p.Add(x => x.UserId, 7).Add(x => x.Start, _start).Add(x => x.End, _end));

        cut.WaitForAssertion(() => Assert.Equal("Nothing held in this range.", cut.Find("[data-testid='balance-hero-frame'] [data-testid='transaction-values-empty']").TextContent));
        cut.Render(p => p.Add(x => x.HideWhenEmpty, true));
        Assert.Empty(cut.FindAll("[data-testid='balance-hero-frame']"));
    }

    [Fact]
    public async Task DifferentRangeSnapshot_ReservesChartSpaceWithoutPaintingItsBalance()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var backend = new Backend(() => pending.Task);
        backend.Snapshots.Stored[_key] = new TransactionDailyValuesSnapshot
        {
            UserId = 7,
            Scope = "::2026-09-06:2026-12-07",
            Values = Values(900),
        };
        await using var context = CreateContext(backend);
        var cut = context.Render<TransactionValueHero>(p => p.Add(x => x.UserId, 7)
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
        backend.Snapshots.Stored[_key] = new TransactionDailyValuesSnapshot
        {
            UserId = 7,
            Scope = wrongScope ? ":PLN:2026-09-06:2026-12-07" : ":PLN:2026-09-07:2026-12-07",
            Values = Values(900),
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
        backend.Snapshots.Stored[_key] = new TransactionDailyValuesSnapshot
        {
            UserId = 7,
            Scope = ":PLN:2026-09-07:2026-12-07",
            Values = Values(900),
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

        cut.WaitForAssertion(() => Assert.Contains("Couldn't load the chart.", cut.Markup));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturningTomorrow_PaintsTheLastChartOfThePreset_AndKeepsItWhenTheRefreshFails(bool succeeds)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var backend = new Backend(() => pending.Task);
        backend.Snapshots.Stored[_key] = new TransactionDailyValuesSnapshot { UserId = 7, Scope = "::3M", Values = Values(900), FetchedAtUtc = DateTime.UtcNow };
        await using var context = CreateContext(backend);
        IReadOnlyList<TransactionKindDto>? held = null;
        var cut = context.Render<TransactionValueHero>(p => p.Add(x => x.UserId, 7).Add(x => x.Preset, "3M").Add(x => x.Start, _start.AddDays(1)).Add(x => x.End, _end.AddDays(1))
            .Add(x => x.HeldKindsChanged, kinds => held = kinds));

        cut.WaitForAssertion(() => Assert.Contains("900.00 PLN", cut.Markup));
        Assert.Equal([TransactionKindDto.Cash], held);

        pending.SetResult(await (succeeds ? Ok(300) : Fail()));
        cut.WaitForAssertion(() =>
        {
            Assert.Contains(succeeds ? "300.00 PLN" : "900.00 PLN", cut.Markup);
            Assert.Equal(succeeds ? 0 : 1, cut.FindAll("[data-testid='transaction-values-refresh-error']").Count);
        });
    }

    [Fact]
    public async Task KindsAndCurrencies_AreRequestedTogether()
    {
        var backend = new Backend(() => Ok(200));
        await using var context = CreateContext(backend);
        var cut = context.Render<TransactionValueHero>(p => p.Add(x => x.UserId, 7).Add(x => x.Start, _start).Add(x => x.End, _end)
            .Add(x => x.Kinds, [TransactionKind.Cash, TransactionKind.Bond]).Add(x => x.Currencies, ["PLN", "USD"]));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(_chart)));
        var query = Assert.Single(backend.Requests);
        Assert.Contains("kinds=Cash&kinds=Bond", query);
        Assert.Contains("currencies=PLN&currencies=USD", query);
    }

    private static IRenderedComponent<TransactionValueHero> Render(BunitContext context) =>
        context.Render<TransactionValueHero>(p => p.Add(x => x.UserId, 7).Add(x => x.Start, _start)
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

    private static Task<HttpResponseMessage> Ok(decimal value) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Values(value)) });

    private static TransactionDailyValuesDto Values(decimal cash) => new("PLN", [], [TransactionKindDto.Cash], new(_start.AddDays(-1), cash, 0, 0, 0),
        [new(_start, cash, 0, 0, 0), new(_end, cash, 0, 0, 0)]);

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