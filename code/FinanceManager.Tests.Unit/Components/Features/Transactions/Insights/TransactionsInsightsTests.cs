using Bunit;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Insights.Components;
using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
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
    private static readonly TransactionLogQuery _defaultQuery = new(_start, _end);

    [Fact]
    public async Task Desktop_ShowsTheColumn_WithOneLargeAmountForASingleLine()
    {
        var backend = new Backend(_ => Ok([new(TransactionKindDto.Cash, "PLN", -477m, 195)]));
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.Equal("-477.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));
        Assert.NotNull(cut.Find("aside[data-testid='transactions-insights-column'][aria-label='Insights']"));
        Assert.Empty(cut.FindAll("[data-testid='transactions-insights-drawer']"));
        Assert.Empty(cut.FindAll("[data-testid='range-change-unpriced']"));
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
        Assert.Empty(cut.FindAll("[data-testid='range-change-unpriced']"));
    }

    [Fact]
    public async Task UnpricedTrades_ShowAWarningMarker_OnBothSingleAndMultiLineCards()
    {
        var singleBackend = new Backend(_ => Ok([new(TransactionKindDto.Investment, "USD", -2m, 1, UnpricedCount: 1)]));
        await using var singleContext = CreateContext(singleBackend);
        var single = Render(singleContext, isMobile: false);

        single.WaitForAssertion(() =>
        {
            var marker = Assert.Single(single.FindAll("[data-testid='range-change-unpriced']"));
            Assert.Equal("1 trade is missing a price — its value is excluded from this total.", marker.GetAttribute("aria-label"));
        });

        var multiBackend = new Backend(_ => Ok(
        [
            new(TransactionKindDto.Cash, "PLN", -477m, 195),
            new(TransactionKindDto.Investment, "USD", -5m, 3, UnpricedCount: 2),
        ]));
        await using var multiContext = CreateContext(multiBackend);
        var multi = Render(multiContext, isMobile: false);

        multi.WaitForAssertion(() =>
        {
            var marker = Assert.Single(multi.FindAll("[data-testid='range-change-unpriced']"));
            Assert.Equal("2 trades are missing a price — their values are excluded from this total.", marker.GetAttribute("aria-label"));
        });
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
        Assert.Null(drawer.GetAttribute("aria-labelledby"));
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

        cut.Render(parameters => parameters.Add(p => p.Open, false));
        drawer = cut.Find("[data-testid='transactions-insights-drawer']");
        Assert.Null(drawer.GetAttribute("aria-labelledby"));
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
        var scope = RangeChangeModel.ScopeOf(_defaultQuery);
        backend.Snapshots.Stored["transactions-range-change:v2:7"] = new RangeChangeSnapshot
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
            var stored = Assert.IsType<RangeChangeSnapshot>(backend.Snapshots.Stored["transactions-range-change:v2:7"]);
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
        backend.Snapshots.Stored["transactions-range-change:v2:7"] = new RangeChangeSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(_defaultQuery with { Kinds = [TransactionKind.Bond] }),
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

    [Fact]
    public async Task ChangingDirection_ReloadsTheCardWithTheNewDirection()
    {
        var directions = new List<string?>();
        var backend = new Backend(request =>
        {
            var direction = QueryHelpers.ParseQuery(request.RequestUri!.Query).TryGetValue("direction", out var value) ? value.ToString() : null;
            directions.Add(direction);
            var net = direction switch { "In" => 150m, "Out" => -60m, _ => 90m };
            return Ok([new(TransactionKindDto.Cash, "PLN", net, 1)]);
        });
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);
        cut.WaitForAssertion(() => Assert.Equal("+90.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Direction = TransactionFlow.In }));
        cut.WaitForAssertion(() => Assert.Equal("+150.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Direction = TransactionFlow.Out }));
        cut.WaitForAssertion(() => Assert.Equal("-60.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));

        Assert.Equal([null, "In", "Out"], directions);
    }

    [Fact]
    public async Task AssetAppreciation_ShowsSeparateSignedGainsOnlyForOneSupportedKind()
    {
        var backend = new Backend(_ => Ok([]), _ => Appreciation(
        [
            new("EUR", 100m, 120m, 1, 0, 0),
            new("USD", 200m, 180m, 1, 0, 0),
            new(null, 0m, 0m, 0, 1, 0),
        ]));
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: true, open: true);
        Assert.Empty(cut.FindAll("[data-testid='asset-appreciation-card']"));

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Kinds = [TransactionKind.Investment] }));

        cut.WaitForAssertion(() =>
        {
            var drawer = cut.Find("[data-testid='transactions-insights-drawer']");
            var gains = drawer.QuerySelectorAll("[data-testid='asset-appreciation-gain']");
            Assert.Equal(["+20.00 EUR", "-20.00 USD"], gains.Select(g => g.TextContent.Trim()));
            Assert.Contains("+20.0%", drawer.TextContent);
            Assert.Contains("-10.0%", drawer.TextContent);
            Assert.Contains("1 position unavailable because the currency is unknown.", drawer.TextContent);
        });

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Kinds = [TransactionKind.Bond, TransactionKind.Investment] }));
        Assert.Empty(cut.FindAll("[data-testid='asset-appreciation-card']"));
    }

    [Fact]
    public async Task AssetAppreciation_HasLoadingRetryAndEmptyStates_AndAnEditReloads()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        var backend = new Backend(_ => Ok([]), _ => ++calls switch
        {
            1 => release.Task,
            2 => Appreciation([]),
            _ => Appreciation([new("PLN", 0m, 125m, 1, 0, 0)]),
        });
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: false);
        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Kinds = [TransactionKind.Bond] }));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='asset-appreciation-loading']")));

        release.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='asset-appreciation-error']")));
        cut.Find("[data-testid='asset-appreciation-error'] button").Click();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='asset-appreciation-empty']")));

        await cut.InvokeAsync(() => context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync());
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("+125.00 PLN", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim());
            Assert.DoesNotContain("%", cut.Find("[data-testid='asset-appreciation-card']").TextContent);
        });
    }

    [Fact]
    public async Task AssetAppreciation_PaintsMatchingSnapshotAndRefreshesByCurrencyAndEndDate()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>();
        var releaseChanged = new TaskCompletionSource<HttpResponseMessage>();
        var requests = new List<Uri>();
        var backend = new Backend(_ => Ok([]), request =>
        {
            requests.Add(request.RequestUri!);
            return requests.Count == 1 ? release.Task : releaseChanged.Task;
        });
        var selection = _defaultQuery with { Kinds = [TransactionKind.Investment], Currencies = ["PLN"] };
        backend.Snapshots.Stored["transactions-asset-appreciation:v1:7:Investment"] = new AssetAppreciationSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(selection with { Start = selection.End }),
            Groups = [new("PLN", 100m, 110m, 1, 0, 0)],
        };
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: false);
        cut.Render(parameters => parameters.Add(p => p.Query, selection));
        cut.WaitForAssertion(() => Assert.Equal("+10.00 PLN", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));

        var end = _end.AddDays(-1);
        cut.Render(parameters => parameters.Add(p => p.Query, selection with { Currencies = ["USD"], End = end }));
        // The stored snapshot belongs to the PLN selection, so the changed selection shows the skeleton, not that snapshot.
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='asset-appreciation-loading']")));
        Assert.DoesNotContain("+10.00 PLN", cut.Find("[data-testid='asset-appreciation-card']").TextContent);

        releaseChanged.SetResult(await Appreciation([new("USD", 100m, 105m, 1, 0, 0)]));
        cut.WaitForAssertion(() => Assert.Equal("+5.00 USD", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));
        var query = QueryHelpers.ParseQuery(requests[1].Query);
        Assert.Equal("USD", query["currencies"]);
        Assert.Equal("Investment", query["kind"]);
        Assert.Equal(end.ToString("O"), query["asOf"]);
        release.SetResult(await Appreciation([new("PLN", 100m, 150m, 1, 0, 0)]));
        cut.WaitForAssertion(() => Assert.Equal("+5.00 USD", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AssetAppreciation_ReloadsForALaterEndOnTheSameDay(bool snapshotStored)
    {
        var releaseLater = new TaskCompletionSource<HttpResponseMessage>();
        var requests = new List<Uri>();
        var backend = new Backend(_ => Ok([]), request =>
        {
            requests.Add(request.RequestUri!);
            return requests.Count == 1 ? Appreciation([new("PLN", 100m, 110m, 1, 0, 0)]) : releaseLater.Task;
        });
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: false);
        var selection = _defaultQuery with { Kinds = [TransactionKind.Bond] };
        cut.Render(parameters => parameters.Add(p => p.Query, selection));
        cut.WaitForAssertion(() => Assert.Equal("+10.00 PLN", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));
        // A failed snapshot write leaves nothing stored, so the later end's run finds no snapshot to paint.
        if (!snapshotStored) Assert.True(backend.Snapshots.Stored.TryRemove("transactions-asset-appreciation:v1:7:Bond", out _));

        // Re-selecting the preset two hours later keeps the day, so only the exact end tells the card to reload.
        var later = _end.AddHours(2);
        cut.Render(parameters => parameters.Add(p => p.Query, selection with { End = later }));
        cut.WaitForAssertion(() => Assert.Equal(2, requests.Count));
        Assert.Equal(later.ToString("O"), QueryHelpers.ParseQuery(requests[1].Query)["asOf"]);
        // The same-day values stay painted while the later end refreshes, with or without a stored snapshot.
        Assert.Equal("+10.00 PLN", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid='asset-appreciation-loading']"));

        releaseLater.SetResult(await Appreciation([new("PLN", 100m, 112m, 1, 0, 0)]));
        cut.WaitForAssertion(() => Assert.Equal("+12.00 PLN", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));
    }

    [Fact]
    public async Task AssetAppreciation_SameDayReloadDoesNotRepaintAnOlderStoredSnapshotOverShownValues()
    {
        var releaseLater = new TaskCompletionSource<HttpResponseMessage>();
        var requests = new List<Uri>();
        var backend = new Backend(_ => Ok([]), request =>
        {
            requests.Add(request.RequestUri!);
            return requests.Count == 1 ? Appreciation([new("PLN", 100m, 110m, 1, 0, 0)]) : releaseLater.Task;
        });
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: false);
        var selection = _defaultQuery with { Kinds = [TransactionKind.Bond] };
        cut.Render(parameters => parameters.Add(p => p.Query, selection));
        cut.WaitForAssertion(() => Assert.Equal("+10.00 PLN", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));
        // A failed replacement write leaves an older entry for the same scope in storage.
        backend.Snapshots.Stored["transactions-asset-appreciation:v1:7:Bond"] = new AssetAppreciationSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(selection with { Start = selection.End }),
            Groups = [new("PLN", 100m, 105m, 1, 0, 0)],
        };

        cut.Render(parameters => parameters.Add(p => p.Query, selection with { End = _end.AddHours(2) }));
        cut.WaitForAssertion(() => Assert.Equal(2, requests.Count));
        Assert.Equal("+10.00 PLN", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim());

        releaseLater.SetResult(await Appreciation([new("PLN", 100m, 112m, 1, 0, 0)]));
        cut.WaitForAssertion(() => Assert.Equal("+12.00 PLN", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));
    }

    private static IRenderedComponent<TransactionsInsights> Render(BunitContext context, bool isMobile, bool open = false, Action<bool>? openChanged = null) =>
        context.Render<TransactionsInsights>(parameters => parameters
            .Add(p => p.IsMobile, isMobile)
            .Add(p => p.Open, open)
            .Add(p => p.OpenChanged, EventCallback.Factory.Create<bool>(new object(), value => openChanged?.Invoke(value)))
            .Add(p => p.UserId, _userId)
            .Add(p => p.Query, _defaultQuery)
            .Add(p => p.RangeLabel, "3M"));

    private static BunitContext CreateContext(Backend backend)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        context.Services.AddSingleton(new TransactionLogHttpClient(new HttpClient(backend) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton(new AssetsHttpClient(new HttpClient(backend) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton<ISnapshotService>(backend.Snapshots);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator, SnapshotRefreshCoordinator>();
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        return context;
    }

    private static Task<HttpResponseMessage> Ok(List<TransactionRangeChangeDto> lines) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(lines) });

    private static Task<HttpResponseMessage> Appreciation(List<AssetAppreciationGroupDto> groups) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(groups) });

    private sealed class Backend(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond,
        Func<HttpRequestMessage, Task<HttpResponseMessage>>? appreciate = null) : HttpMessageHandler
    {
        public SnapshotStore Snapshots { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/api/Assets/GetAssetAppreciation/7" && appreciate is not null)
                return appreciate(request);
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