using Bunit;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Insights.Components;
using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Insights;

[Trait("Category", "Unit")]
public sealed class TransactionsInsightsTests
{
    private const int _userId = 7;
    private static readonly DateTime _start = new(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Desktop_ShowsTheColumn_WithOneLargeAmountForASingleLine()
    {
        var backend = new Backend(_ => Ok([new(TransactionKindDto.Cash, "PLN", -477m, 195)]));
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.Equal("-477.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));
        Assert.NotNull(cut.Find("aside[data-testid='transactions-insights-column'][aria-label='Insights']"));
        Assert.Empty(cut.FindAll("[data-testid='transactions-insights-drawer']"));
        Assert.Contains("Range change · 3M", cut.Markup);
        Assert.Contains("Cash · PLN · 195 transactions", cut.Find("[data-testid='range-change-card']").TextContent);
    }

    [Fact]
    public async Task SeveralLines_AreListedSeparately_WithoutAnyTotal()
    {
        var backend = new Backend(_ => Ok(
        [
            new(TransactionKindDto.Cash, "PLN", -477m, 195),
            new(TransactionKindDto.Cash, "USD", -85m, 1),
            new(TransactionKindDto.Bond, null, 9m, 3),
            new(TransactionKindDto.Investment, "USD", -1383.13m, 4),
        ]));
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll("[data-testid='range-change-lines'] li").Count));
        Assert.Equal(["-477.00 PLN", "-85.00 USD", "+9 units", "-1,383.13 USD"],
            cut.FindAll(".fm-range-change-amount").Select(amount => amount.TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-testid='range-change-amount']"));
    }

    [Fact]
    public async Task Mobile_DrawerIsInertUntilOpened_AndEscapeClosesIt()
    {
        var backend = new Backend(_ => Ok([]));
        await using var context = CreateContext(backend);
        var openChanges = new List<bool>();

        var cut = Render(context, isMobile: true, open: false, openChanged: openChanges.Add);

        var drawer = cut.Find("[data-testid='transactions-insights-drawer']");
        Assert.True(drawer.HasAttribute("inert"));
        Assert.Equal("true", drawer.GetAttribute("aria-hidden"));
        Assert.Null(drawer.GetAttribute("role"));
        Assert.Empty(cut.FindAll("aside"));

        cut.Render(parameters => parameters.Add(p => p.Open, true));
        drawer = cut.Find("[data-testid='transactions-insights-drawer']");
        Assert.False(drawer.HasAttribute("inert"));
        Assert.Equal("dialog", drawer.GetAttribute("role"));
        Assert.Equal("true", drawer.GetAttribute("aria-modal"));
        Assert.Equal("Insights", cut.Find($"#{drawer.GetAttribute("aria-labelledby")}").TextContent);

        drawer.KeyDown("Escape");
        cut.Find("[data-testid='transactions-insights-close']").Click();
        Assert.Equal([false, false], openChanges);
    }

    [Fact]
    public async Task SwitchingToDesktop_ClosesTheOpenDrawer()
    {
        var backend = new Backend(_ => Ok([]));
        await using var context = CreateContext(backend);
        var openChanges = new List<bool>();
        var cut = Render(context, isMobile: true, open: true, openChanged: openChanges.Add);

        cut.Render(parameters => parameters.Add(p => p.IsMobile, false));

        Assert.Equal([false], openChanges);
    }

    [Fact]
    public async Task PaintsTheSnapshotOfTheSameSelection_ThenReplacesItWithTheFreshLines()
    {
        var release = new TaskCompletionSource();
        var backend = new Backend(async _ =>
        {
            await release.Task;
            return await Ok([new(TransactionKindDto.Cash, "PLN", 10m, 1)]);
        });
        await using var context = CreateContext(backend);
        var scope = RangeChangeModel.ScopeOf(_start, _end, TransactionLogFilter.None, null);
        backend.Snapshots.Stored["transactions-range-change:v1:7"] = new RangeChangeSnapshot
        {
            UserId = _userId,
            Scope = scope,
            Lines = [new(TransactionKind.Cash, "PLN", 4m, 1)],
            SchemaVersion = SnapshotBase.CurrentSchemaVersion,
        };

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.Equal("+4.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));
        release.SetResult();
        cut.WaitForAssertion(() => Assert.Equal("+10.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));
        cut.WaitForAssertion(() =>
        {
            var stored = Assert.IsType<RangeChangeSnapshot>(backend.Snapshots.Stored["transactions-range-change:v1:7"]);
            Assert.Equal(10m, Assert.Single(stored.Lines).Net);
        });
    }

    [Fact]
    public async Task DoesNotPaintASnapshotOfAnotherSelection()
    {
        var release = new TaskCompletionSource();
        var backend = new Backend(async _ =>
        {
            await release.Task;
            return await Ok([]);
        });
        await using var context = CreateContext(backend);
        backend.Snapshots.Stored["transactions-range-change:v1:7"] = new RangeChangeSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(_start, _end, new TransactionLogFilter([TransactionKind.Bond], []), null),
            Lines = [new(TransactionKind.Bond, null, 4m, 1)],
            SchemaVersion = SnapshotBase.CurrentSchemaVersion,
        };

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='range-change-loading']")));
        release.SetResult();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='range-change-empty']")));
    }

    [Fact]
    public async Task AFailedFirstLoad_OffersRetry_AndAnEditReloads()
    {
        var calls = 0;
        var backend = new Backend(_ => ++calls == 1
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
            : Ok([new(TransactionKindDto.Cash, "PLN", -1m, 1)]));
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='range-change-error']")));
        cut.Find("[data-testid='range-change-error'] button").Click();
        cut.WaitForAssertion(() => Assert.Equal("-1.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));

        await cut.InvokeAsync(() => context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync());
        cut.WaitForAssertion(() => Assert.Equal(3, calls));
    }

    private static IRenderedComponent<TransactionsInsights> Render(BunitContext context, bool isMobile, bool open = false, Action<bool>? openChanged = null) =>
        context.Render<TransactionsInsights>(parameters => parameters
            .Add(p => p.IsMobile, isMobile)
            .Add(p => p.Open, open)
            .Add(p => p.OpenChanged, EventCallback.Factory.Create<bool>(new object(), value => openChanged?.Invoke(value)))
            .Add(p => p.UserId, _userId)
            .Add(p => p.RangeStart, _start)
            .Add(p => p.RangeEnd, _end)
            .Add(p => p.RangeLabel, "3M"));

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
        return context;
    }

    private static Task<HttpResponseMessage> Ok(List<TransactionRangeChangeDto> lines) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(lines) });

    private sealed class Backend(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public SnapshotStore Snapshots { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/TransactionLog/RangeChange/7", request.RequestUri!.AbsolutePath);
            return respond(request);
        }
    }

    private sealed class SnapshotStore : ISnapshotService
    {
        public ConcurrentDictionary<string, SnapshotBase> Stored { get; } = [];

        public Task<T?> GetAsync<T>(string key) where T : SnapshotBase => Task.FromResult(Stored.GetValueOrDefault(key) as T);

        public Task SetAsync<T>(string key, T snapshot) where T : SnapshotBase
        {
            Stored[key] = snapshot;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key)
        {
            Stored.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }
}