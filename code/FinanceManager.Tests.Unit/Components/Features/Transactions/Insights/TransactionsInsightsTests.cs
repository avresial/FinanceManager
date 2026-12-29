using Bunit;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Insights.Components;
using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using TestContext = Xunit.TestContext;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Insights;

[Trait("Category", "Unit")]
public sealed class TransactionsInsightsTests
{
    private const int _userId = 7;
    private static readonly DateTime _start = new(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TransactionLogQuery _defaultQuery = new(_start, _end);

    [Fact]
    public async Task Desktop_ShowsTheColumn_WithTheSameRegisterForASingleLine()
    {
        var backend = new Backend(_ => Ok([new(TransactionKindDto.Cash, "PLN", -477m, 195)]));
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.Equal("-477.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));
        Assert.NotNull(cut.Find("aside[data-testid='transactions-insights-column'][aria-label='Insights']"));
        Assert.Empty(cut.FindAll("[data-testid='transactions-insights-drawer']"));
        Assert.Empty(cut.FindAll("[data-testid='range-change-unpriced']"));
        Assert.Contains("Range change · 3M", cut.Markup);
        Assert.Single(cut.FindAll("[data-testid='range-change-card'] [aria-label='About Range change card'][tabindex='0']"));
        Assert.Single(cut.FindAll("[data-testid='top-movers-card'] [aria-label='About Top movers card'][tabindex='0']"));
        Assert.Contains("PLN cash · 195", cut.Find("[data-testid='range-change-card']").TextContent);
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
            cut.FindAll("[data-testid='range-change-amount']").Select(amount => amount.TextContent.Trim()));
        Assert.Equal(4, cut.FindAll("[data-testid='range-change-lines'] [data-testid='range-change-amount']").Count);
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
        // Focusing Close instead would let the Enter that opened the drawer click it and shut the drawer again.
        Assert.Equal(DefaultFocus.Element, cut.FindComponent<MudFocusTrap>().Instance.DefaultFocus);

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

        var counts = new ConcurrentQueue<int?>();
        var cut = Render(context, isMobile: false, matchCountChanged: counts.Enqueue);

        cut.WaitForAssertion(() => Assert.Equal("+4.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));
        Assert.Equal(new int?[] { null }, counts);
        release.SetResult();
        cut.WaitForAssertion(() => Assert.Equal("+10.00 PLN", cut.Find("[data-testid='range-change-amount']").TextContent.Trim()));
        cut.WaitForAssertion(() => Assert.Equal(new int?[] { null, 1 }, counts));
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
            Assert.Single(drawer.QuerySelectorAll("[data-testid='asset-appreciation-card'] [aria-label='About Asset appreciation card'][tabindex='0']"));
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
        // The PLN values keep the card's height, marked as stale, until the USD ones arrive.
        cut.WaitForAssertion(() => Assert.Contains("+10.00 PLN", cut.Find("[data-testid='asset-appreciation-card'] .fm-stale[aria-busy=true]").TextContent));

        releaseChanged.SetResult(await Appreciation([new("USD", 100m, 105m, 1, 0, 0)]));
        cut.WaitForAssertion(() => Assert.Equal("+5.00 USD", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-testid='asset-appreciation-card'] .fm-stale"));
        var query = QueryHelpers.ParseQuery(requests[1].Query);
        Assert.Equal("USD", query["currencies"]);
        Assert.Equal("Investment", query["kind"]);
        Assert.Equal(end.ToString("O"), query["asOf"]);
        release.SetResult(await Appreciation([new("PLN", 100m, 150m, 1, 0, 0)]));
        cut.WaitForAssertion(() => Assert.Equal("+5.00 USD", cut.Find("[data-testid='asset-appreciation-gain']").TextContent.Trim()));
    }

    [Fact]
    public async Task TopMovers_ListsTheLargestEachWayInNativeAmounts_AndTheToggleShowsOneListAtATime()
    {
        var backend = new Backend(_ => Ok([]), movers: _ => Movers(new("PLN",
            [
                new(TransactionKindDto.Bond, 4, _end, "EDO1235", null, 3m, null),
                new(TransactionKindDto.Dividend, 6, _end.AddDays(-1), "iShares Core S&P 500", null, 10m, "USD"),
            ],
            [new(TransactionKindDto.Investment, 5, _end.AddDays(-3), "CSPX", "Buy", -500.01m, "USD")],
            ["EUR"])));
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid='top-movers-inflows'] li").Count));
        var card = cut.Find("[data-testid='top-movers-card']");
        Assert.Equal(["6 Dec | EDO1235 | +3 units", "5 Dec | iShares Core S&P 500 | +10.00 USD"],
            cut.FindAll("[data-testid='top-movers-inflows'] li").Select(Row));
        Assert.Equal(["3 Dec | CSPX · Buy | -500.01 USD"], cut.FindAll("[data-testid='top-movers-outflows'] li").Select(Row));
        Assert.Contains("Inflows", card.TextContent);
        Assert.Contains("Outflows", card.TextContent);
        Assert.Equal("EUR entries not ranked: no exchange rate.", cut.Find("[data-testid='top-movers-unranked']").TextContent.Trim());

        cut.FindAll("[data-testid='top-movers-card'] .mud-toggle-item").Single(item => item.TextContent.Trim() == "In").Click();
        Assert.Single(cut.FindAll("[data-testid='top-movers-inflows']"));
        Assert.Empty(cut.FindAll("[data-testid='top-movers-outflows']"));
        Assert.DoesNotContain("Inflows", cut.Find("[data-testid='top-movers-card']").TextContent);

        cut.FindAll("[data-testid='top-movers-card'] .mud-toggle-item").Single(item => item.TextContent.Trim() == "Out").Click();
        Assert.Empty(cut.FindAll("[data-testid='top-movers-inflows']"));
        Assert.Single(cut.FindAll("[data-testid='top-movers-outflows']"));
    }

    [Fact]
    public async Task TopMovers_ShowsEmptyListsLoadingAndRetry_AndAnEditReloads()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>();
        var calls = 0;
        var backend = new Backend(_ => Ok([]), movers: _ => ++calls switch
        {
            1 => release.Task,
            2 => Movers(new("PLN", [], [], [])),
            _ => Movers(new("PLN", [new(TransactionKindDto.Cash, 1, _end, "Salary", "Core", 100m, "PLN")], [], [])),
        });
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: true, open: true);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='top-movers-loading']")));
        release.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='top-movers-error']")));
        cut.Find("[data-testid='top-movers-error'] button").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("No entries in range.", cut.Find("[data-testid='top-movers-inflows-empty']").TextContent.Trim());
            Assert.Equal("No entries in range.", cut.Find("[data-testid='top-movers-outflows-empty']").TextContent.Trim());
        });
        Assert.Empty(cut.FindAll("[data-testid='top-movers-unranked']"));

        await cut.InvokeAsync(() => context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync());
        cut.WaitForAssertion(() => Assert.Equal("6 Dec | Salary | +100.00 PLN", Row(cut.Find("[data-testid='top-movers-inflows'] li"))));
    }

    [Fact]
    public async Task TopMovers_PaintsAMatchingSnapshotOnlyWhileEmpty_AndReloadsForALaterEndOnTheSameDay()
    {
        var requests = new List<Uri>();
        var releaseFirst = new TaskCompletionSource<HttpResponseMessage>();
        var releaseEdit = new TaskCompletionSource<HttpResponseMessage>();
        var backend = new Backend(_ => Ok([]), movers: request =>
        {
            requests.Add(request.RequestUri!);
            return requests.Count switch
            {
                1 => releaseFirst.Task,
                2 => releaseEdit.Task,
                _ => Movers(new("PLN", [new(TransactionKindDto.Cash, 3, _end, "Later", null, 30m, "PLN")], [], [])),
            };
        });
        backend.Snapshots.Stored["transactions-top-movers:v2:7"] = new TopMoversSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(_defaultQuery with { End = _end.AddHours(-1) }),
            Movers = new("PLN", [new(TransactionKindDto.Cash, 1, _end, "Stored", null, 10m, "PLN")], [], []),
            SchemaVersion = SnapshotBase.CurrentSchemaVersion,
        };
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);
        cut.WaitForAssertion(() => Assert.StartsWith("6 Dec | Stored |", Row(cut.Find("[data-testid='top-movers-inflows'] li"))));
        releaseFirst.SetResult(await Movers(new("PLN", [new(TransactionKindDto.Cash, 2, _end, "Fresh", null, 20m, "PLN")], [], [])));
        cut.WaitForAssertion(() => Assert.StartsWith("6 Dec | Fresh |", Row(cut.Find("[data-testid='top-movers-inflows'] li"))));

        // An edit refreshes while the card shows the fresh movers: the older stored entry must not replace them in the meantime.
        backend.Snapshots.Stored["transactions-top-movers:v2:7"] = new TopMoversSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(_defaultQuery),
            Movers = new("PLN", [new(TransactionKindDto.Cash, 1, _end, "Stored", null, 10m, "PLN")], [], []),
            SchemaVersion = SnapshotBase.CurrentSchemaVersion,
        };
        await cut.InvokeAsync(() => context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync());
        cut.WaitForAssertion(() => Assert.Equal(2, requests.Count));
        Assert.StartsWith("6 Dec | Fresh |", Row(cut.Find("[data-testid='top-movers-inflows'] li")));
        releaseEdit.SetResult(await Movers(new("PLN", [new(TransactionKindDto.Cash, 2, _end, "Fresh", null, 20m, "PLN")], [], [])));

        // A later end on the same day keeps the day-normalised scope but is a different range, so it reloads.
        var laterEnd = _end.AddHours(2);
        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { End = laterEnd }));
        cut.WaitForAssertion(() => Assert.StartsWith("6 Dec | Later |", Row(cut.Find("[data-testid='top-movers-inflows'] li"))));
        Assert.Equal(laterEnd.ToString("O"), QueryHelpers.ParseQuery(requests[^1].Query)["end"].ToString());
    }

    [Fact]
    public async Task TopMovers_DoesNotPaintASnapshotFetchedBeforeTheLatestChange()
    {
        // An entry deleted in another tab or an earlier visit: the movers stored before it would show it again until the refresh lands.
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        var backend = new Backend(_ => Ok([]), movers: _ => pending.Task);
        var changedAt = DateTime.UtcNow.AddMinutes(-1);
        backend.Snapshots.Stored["transactions-changed-at:v1:7"] = new TransactionsChangeMarker { ChangedAtUtc = changedAt };
        backend.Snapshots.Stored["transactions-top-movers:v2:7"] = new TopMoversSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(_defaultQuery),
            Movers = new("PLN", [new(TransactionKindDto.Cash, 1, _end, "Deleted", null, 10m, "PLN")], [], []),
            SchemaVersion = SnapshotBase.CurrentSchemaVersion,
            FetchedAtUtc = changedAt.AddMinutes(-1),
        };
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='top-movers-loading']")));
        Assert.Empty(cut.FindAll("[data-testid='top-movers-inflows'] li"));
        var written = backend.Snapshots.NextWrite("transactions-top-movers:v2:7");
        pending.SetResult(await Movers(new("PLN", [new(TransactionKindDto.Cash, 2, _end, "Fresh", null, 20m, "PLN")], [], [])));
        cut.WaitForAssertion(() => Assert.StartsWith("6 Dec | Fresh |", Row(cut.Find("[data-testid='top-movers-inflows'] li"))));
        await written;
        Assert.True(((TopMoversSnapshot)backend.Snapshots.Stored["transactions-top-movers:v2:7"]).FetchedAtUtc > changedAt);
    }

    [Fact]
    public async Task TopMovers_RejectsASnapshotWhenAChangeIsRecordedDuringItsRead()
    {
        const string moversKey = "transactions-top-movers:v2:7";
        var backend = new Backend(_ => Ok([]), movers: _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var changedAt = DateTime.UtcNow;
        backend.Snapshots.Stored[moversKey] = new TopMoversSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(_defaultQuery),
            Movers = new("PLN", [new(TransactionKindDto.Cash, 1, _end, "Deleted", null, 10m, "PLN")], [], []),
            SchemaVersion = SnapshotBase.CurrentSchemaVersion,
            FetchedAtUtc = changedAt.AddMinutes(-1),
        };
        backend.Snapshots.OnRead = key =>
        {
            if (key == moversKey)
                backend.Snapshots.Stored["transactions-changed-at:v1:7"] = new TransactionsChangeMarker { ChangedAtUtc = changedAt };
        };
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() =>
        {
            Assert.NotNull(cut.Find("[data-testid='top-movers-error'] button"));
            Assert.Empty(cut.FindAll("[data-testid='top-movers-inflows'] li"));
        });
    }

    [Fact]
    public async Task TopMovers_AnEarlierRunFinishingItsSnapshotWriteLate_KeepsTheNewerSelectionsRetry()
    {
        var calls = 0;
        var backend = new Backend(_ => Ok([]), movers: _ => ++calls == 1
            ? Movers(new("PLN", [new(TransactionKindDto.Cash, 1, _end, "First", null, 10m, "PLN")], [], []))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var releaseWrite = new TaskCompletionSource();
        backend.Snapshots.BeforeWrite = key => key == "transactions-top-movers:v2:7" ? releaseWrite.Task : Task.CompletedTask;
        await using var context = CreateContext(backend);

        // The first selection paints its movers, then pauses in the coordinator's snapshot write.
        var cut = Render(context, isMobile: false);
        cut.WaitForAssertion(() => Assert.StartsWith("6 Dec | First |", Row(cut.Find("[data-testid='top-movers-inflows'] li"))));

        // Another selection fails with nothing stored, so the card offers Retry.
        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Start = _start.AddDays(-1) }));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='top-movers-error']")));

        // The first run's write then completes; it must not clear the newer selection's Retry.
        var written = backend.Snapshots.NextWrite("transactions-top-movers:v2:7");
        releaseWrite.SetResult();
        await written;
        await cut.InvokeAsync(() => { });
        Assert.NotNull(cut.Find("[data-testid='top-movers-error']"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherSelection_KeepsThePreviousValuesAsStale_UntilTheNewOnesArriveOrFail(bool succeeds)
    {
        var lines = new TaskCompletionSource<HttpResponseMessage>();
        var movers = new TaskCompletionSource<HttpResponseMessage>();
        var (lineCalls, moverCalls) = (0, 0);
        var backend = new Backend(
            _ => ++lineCalls == 1 ? Ok([new(TransactionKindDto.Cash, "PLN", -1m, 1)]) : lines.Task,
            movers: _ => ++moverCalls == 1 ? Movers(new("PLN", [new(TransactionKindDto.Cash, 1, _end, "Old", null, 10m, "PLN")], [], [])) : movers.Task);
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: false);
        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll("[data-testid='range-change-amount']"));
            Assert.Single(cut.FindAll("[data-testid='top-movers-inflows'] li"));
        });
        Assert.Empty(cut.FindAll(".fm-stale"));

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Direction = TransactionFlow.In }));

        cut.WaitForAssertion(() => Assert.Equal((2, 2), (lineCalls, moverCalls)));
        Assert.Single(cut.FindAll(".fm-stale[aria-busy=true] [data-testid='range-change-amount']"));
        Assert.Single(cut.FindAll(".fm-stale[aria-busy=true] [data-testid='top-movers-inflows'] li"));

        lines.SetResult(succeeds ? await Ok([new(TransactionKindDto.Cash, "PLN", 5m, 1)]) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        movers.SetResult(succeeds
            ? await Movers(new("PLN", [new(TransactionKindDto.Cash, 2, _end, "New", null, 20m, "PLN")], [], []))
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll(".fm-stale"));
            Assert.DoesNotContain("Old", cut.Markup);
            Assert.Equal(succeeds ? 0 : 1, cut.FindAll("[data-testid='range-change-error']").Count);
            Assert.Equal(succeeds ? 0 : 1, cut.FindAll("[data-testid='top-movers-error']").Count);
        });
    }

    [Fact]
    public async Task TopMovers_UnpricedTradesLeftOut_AreNotedAndEmptyListsSayNothingWasRanked()
    {
        var backend = new Backend(_ => Ok([]), movers: _ => Movers(new("PLN", [], [], [], UnpricedTrades: 2)));
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.Equal("2 trades not ranked: no price.", cut.Find("[data-testid='top-movers-unpriced']").TextContent.Trim()));
        Assert.Equal("No ranked entries.", cut.Find("[data-testid='top-movers-inflows-empty']").TextContent.Trim());
    }

    [Fact]
    public async Task TopMovers_AnEmptyListBesideAnUnrankedCurrency_SaysNothingWasRanked()
    {
        var backend = new Backend(_ => Ok([]), movers: _ => Movers(new("PLN",
            [new(TransactionKindDto.Cash, 1, _end, "Salary", null, 100m, "PLN")], [], ["USD"])));
        await using var context = CreateContext(backend);

        var cut = Render(context, isMobile: false);

        cut.WaitForAssertion(() => Assert.Equal("No ranked entries.", cut.Find("[data-testid='top-movers-outflows-empty']").TextContent.Trim()));
        Assert.Equal("USD entries not ranked: no exchange rate.", cut.Find("[data-testid='top-movers-unranked']").TextContent.Trim());
    }

    [Fact]
    public async Task TopMovers_SwitchingBetweenColumnAndDrawer_KeepsTheLoadedMoversWithoutAnotherRequest()
    {
        var requests = 0;
        var backend = new Backend(_ => Ok([]), movers: _ =>
        {
            requests++;
            return Movers(new("PLN", [new(TransactionKindDto.Cash, 1, _end, "Salary", null, 100m, "PLN")], [], []));
        });
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: false);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='top-movers-inflows'] li")));

        cut.Render(parameters => parameters.Add(p => p.IsMobile, true).Add(p => p.Open, true));

        Assert.Equal("6 Dec | Salary | +100.00 PLN",
            Row(cut.Find("[data-testid='transactions-insights-drawer'] [data-testid='top-movers-inflows'] li")));
        Assert.Equal(1, requests);
    }

    // The register presents the date, title and native amount in reading order.
    private static string Row(AngleSharp.Dom.IElement item) =>
        string.Join(" | ", item.Children.Select(text => text.TextContent.Trim()));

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

    [Fact]
    public async Task MatchCount_IgnoresSnapshotsAndClearsOnFailedRefresh()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>();
        var requests = 0;
        var backend = new Backend(_ => ++requests switch
        {
            1 => release.Task,
            2 => Ok([new(TransactionKindDto.Cash, "PLN", 4m, 2)]),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
        });
        await using var context = CreateContext(backend);
        backend.Snapshots.Stored["transactions-range-change:v2:7"] = new RangeChangeSnapshot
        {
            UserId = _userId,
            Scope = RangeChangeModel.ScopeOf(_defaultQuery),
            Lines = [new(TransactionKind.Cash, "PLN", 4m, 2), new(TransactionKind.Bond, null, 3m, 5)],
            SchemaVersion = SnapshotBase.CurrentSchemaVersion,
        };
        var counts = new ConcurrentQueue<int?>();
        var cut = Render(context, isMobile: false, matchCountChanged: counts.Enqueue);

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid='range-change-amount']").Count));
        release.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await cut.InvokeAsync(() => { });
        Assert.Equal(new int?[] { null }, counts);

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Search = "rent" }));
        cut.WaitForAssertion(() => Assert.Equal(new int?[] { null, null, 2 }, counts));
        await cut.InvokeAsync(() => context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync());
        cut.WaitForAssertion(() => Assert.Equal(new int?[] { null, null, 2, null }, counts));
    }

    [Fact]
    public async Task MatchCount_IgnoresAnOlderResponseAfterTheQueryChanges()
    {
        var older = new TaskCompletionSource<HttpResponseMessage>();
        var backend = new Backend(request => request.RequestUri!.Query.Contains("search=rent", StringComparison.Ordinal)
            ? Ok([new(TransactionKindDto.Cash, "PLN", 4m, 2), new(TransactionKindDto.Bond, null, 3m, 5)])
            : older.Task);
        await using var context = CreateContext(backend);
        var counts = new ConcurrentQueue<int?>();
        var cut = Render(context, isMobile: false, matchCountChanged: counts.Enqueue);

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Search = "rent" }));
        cut.WaitForAssertion(() => Assert.Equal(new int?[] { null, null, 7 }, counts));

        older.SetResult(await Ok([new(TransactionKindDto.Cash, "PLN", 15m, 99)]));
        await cut.InvokeAsync(() => { });
        Assert.Equal(new int?[] { null, null, 7 }, counts);
        Assert.DoesNotContain("+15.00 PLN", cut.Markup);
    }

    [Fact]
    public async Task TopMovers_KeepsOutSelectedAcrossFiltersDrawerAndDesktop()
    {
        var backend = new Backend(_ => Ok([]), movers: _ => Movers(new("PLN",
            [new(TransactionKindDto.Cash, 1, _end, "Salary", null, 100m, "PLN")],
            [new(TransactionKindDto.Cash, 2, _end, "Rent", null, -40m, "PLN")], [])));
        await using var context = CreateContext(backend);
        var cut = Render(context, isMobile: true, open: true);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='top-movers-outflows'] li")));
        cut.FindAll("[data-testid='top-movers-mode'] button").Single(button => button.TextContent.Trim() == "Out").Click();

        void AssertOutSelected()
        {
            Assert.Equal("Out", cut.Find("[data-testid='top-movers-mode'] [aria-checked='true']").TextContent.Trim());
            Assert.Empty(cut.FindAll("[data-testid='top-movers-inflows']"));
            Assert.Single(cut.FindAll("[data-testid='top-movers-outflows'] li"));
        }

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Search = "rent" }));
        cut.WaitForAssertion(AssertOutSelected);
        cut.Render(parameters => parameters.Add(p => p.Open, false));
        cut.Render(parameters => parameters.Add(p => p.Open, true));
        AssertOutSelected();
        cut.Render(parameters => parameters.Add(p => p.IsMobile, false));
        AssertOutSelected();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovingComponentOrSelectionCancelsBothReads(bool unmount)
    {
        using var backend = new ControlledReads();
        await using var context = CreateContext(backend, backend.Snapshots);
        var cut = Render(context, isMobile: false);
        var range = await backend.NextRange();
        var movers = await backend.NextMovers();

        if (unmount)
            await context.DisposeComponentsAsync();
        else
            cut.Render(parameters => parameters.Add(p => p.UserId, (int?)null));

        await Task.WhenAll(range.Cancelled, movers.Cancelled).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Empty(backend.Snapshots.Stored);
    }

    [Fact]
    public async Task AFilterChangeAndAnEditCancelBothOlderReadsAndOnlyPublishTheCurrentMatchCount()
    {
        using var backend = new ControlledReads();
        await using var context = CreateContext(backend, backend.Snapshots);
        var counts = new ConcurrentQueue<int?>();
        var cut = Render(context, isMobile: false, matchCountChanged: counts.Enqueue);
        var firstRange = await backend.NextRange();
        var firstMovers = await backend.NextMovers();

        cut.Render(parameters => parameters.Add(p => p.Query, _defaultQuery with { Start = _start.AddDays(1) }));
        var filteredRange = await backend.NextRange();
        var filteredMovers = await backend.NextMovers();
        var sync = context.Services.GetRequiredService<TransactionDataSynchronizationService>();
        await cut.InvokeAsync(sync.NotifyTransactionsChangedAsync);
        var currentRange = await backend.NextRange();
        var currentMovers = await backend.NextMovers();

        await Task.WhenAll(firstRange.Cancelled, firstMovers.Cancelled, filteredRange.Cancelled, filteredMovers.Cancelled)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(currentRange.Token.IsCancellationRequested);
        Assert.False(currentMovers.Token.IsCancellationRequested);
        Assert.Empty(backend.Snapshots.Stored);

        currentRange.Response.SetResult(await Ok([new(TransactionKindDto.Cash, "PLN", 4m, 2)]));
        currentMovers.Response.SetResult(await Movers(new("PLN", [], [], [])));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, counts.LastOrDefault());
            Assert.All(counts.OfType<int>(), count => Assert.Equal(2, count));
            Assert.Contains("4.00 PLN", cut.Find("[data-testid='range-change-card']").TextContent);
            Assert.NotEmpty(cut.FindAll("[data-testid='top-movers-inflows-empty']"));
            Assert.Empty(cut.FindAll("[data-testid='range-change-error'], [data-testid='top-movers-error']"));
        });
    }

    [Fact]
    public async Task RetryingTopMoversAfterATimeoutLeavesRangeChangeInFlight()
    {
        using var backend = new ControlledReads();
        await using var context = CreateContext(backend, backend.Snapshots);
        var cut = Render(context, isMobile: false);
        var range = await backend.NextRange();
        var movers = await backend.NextMovers();
        movers.Response.SetException(new TaskCanceledException("Synthetic HTTP timeout."));
        cut.WaitForElement("[data-testid='top-movers-error'] button");

        var retry = cut.Find("[data-testid='top-movers-error'] button").ClickAsync(new MouseEventArgs());
        var retried = await backend.NextMovers();

        Assert.False(range.Token.IsCancellationRequested);
        retried.Response.SetResult(await Movers(new("PLN", [], [], [])));
        range.Response.SetResult(await Ok([new(TransactionKindDto.Cash, "PLN", 4m, 2)]));
        await retry.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll("[data-testid='top-movers-inflows-empty']"));
            Assert.Contains("4.00 PLN", cut.Find("[data-testid='range-change-card']").TextContent);
        });
    }

    private static IRenderedComponent<TransactionsInsights> Render(BunitContext context, bool isMobile, bool open = false, Action<bool>? openChanged = null, Action<int?>? matchCountChanged = null) =>
        context.Render<TransactionsInsights>(parameters => parameters
            .Add(p => p.IsMobile, isMobile)
            .Add(p => p.Open, open)
            .Add(p => p.OpenChanged, EventCallback.Factory.Create<bool>(new object(), value => openChanged?.Invoke(value)))
            .Add(p => p.MatchCountChanged, EventCallback.Factory.Create<int?>(new object(), value => matchCountChanged?.Invoke(value)))
            .Add(p => p.UserId, _userId)
            .Add(p => p.Query, _defaultQuery)
            .Add(p => p.RangeLabel, "3M"));

    private static BunitContext CreateContext(Backend backend) => CreateContext(backend, backend.Snapshots);

    private static BunitContext CreateContext(HttpMessageHandler backend, SnapshotStore snapshots)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        context.Services.AddSingleton(new TransactionLogHttpClient(new HttpClient(backend) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton(new AssetsHttpClient(new HttpClient(backend) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton<ISnapshotService>(snapshots);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator, SnapshotRefreshCoordinator>();
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        context.Services.AddSingleton(Mock.Of<ILoginService>());
        context.Services.AddSingleton<TransactionsSnapshotStore>();
        return context;
    }

    private static Task<HttpResponseMessage> Ok(List<TransactionRangeChangeDto> lines) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(lines) });

    private static Task<HttpResponseMessage> Appreciation(List<AssetAppreciationGroupDto> groups) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(groups) });

    private static Task<HttpResponseMessage> Movers(TransactionTopMoversDto movers) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(movers) });

    private sealed class Backend(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond,
        Func<HttpRequestMessage, Task<HttpResponseMessage>>? appreciate = null,
        Func<HttpRequestMessage, Task<HttpResponseMessage>>? movers = null) : HttpMessageHandler
    {
        public SnapshotStore Snapshots { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/api/Assets/GetAssetAppreciation/7" && appreciate is not null)
                return appreciate(request);
            if (request.RequestUri!.AbsolutePath == "/api/TransactionLog/TopMovers/7")
                return movers?.Invoke(request) ?? Movers(new("PLN", [], [], []));
            Assert.Equal("/api/TransactionLog/RangeChange/7", request.RequestUri!.AbsolutePath);
            return respond(request);
        }
    }

    private sealed class ControlledReads : HttpMessageHandler
    {
        private readonly Channel<PendingRead> _range = Channel.CreateUnbounded<PendingRead>();
        private readonly Channel<PendingRead> _movers = Channel.CreateUnbounded<PendingRead>();

        public SnapshotStore Snapshots { get; } = new();
        public Task<PendingRead> NextRange() => Next(_range);
        public Task<PendingRead> NextMovers() => Next(_movers);

        private static Task<PendingRead> Next(Channel<PendingRead> reads) =>
            reads.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var read = new PendingRead(cancellationToken);
            var queue = request.RequestUri!.AbsolutePath switch
            {
                "/api/TransactionLog/TopMovers/7" => _movers,
                "/api/TransactionLog/RangeChange/7" => _range,
                _ => throw new InvalidOperationException($"Unexpected request {request.RequestUri}"),
            };
            await queue.Writer.WriteAsync(read, cancellationToken);
            try
            {
                return await read.Response.Task.WaitAsync(cancellationToken);
            }
            finally
            {
                if (cancellationToken.IsCancellationRequested)
                    read.Cancellation.TrySetResult();
            }
        }
    }

    private sealed class PendingRead(CancellationToken token)
    {
        public CancellationToken Token { get; } = token;
        public TaskCompletionSource<HttpResponseMessage> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancellation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Cancelled => Cancellation.Task;
    }

    internal sealed class SnapshotStore : ISnapshotService
    {
        public ConcurrentDictionary<string, SnapshotBase> Stored { get; } = [];

        public Action<string>? OnRead { get; set; }

        public Task<T?> GetAsync<T>(string key) where T : SnapshotBase
        {
            var snapshot = Stored.GetValueOrDefault(key) as T;
            OnRead?.Invoke(key);
            return Task.FromResult(snapshot);
        }

        // Lets a test hold a snapshot write open, as a slow localStorage write would.
        public Func<string, Task>? BeforeWrite { get; set; }

        private readonly ConcurrentDictionary<string, TaskCompletionSource> _writes = [];

        // Completes once the next write of the key is stored; a write does not render, so WaitForAssertion cannot wait for it.
        public Task NextWrite(string key) =>
            _writes.GetOrAdd(key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(TimeSpan.FromSeconds(5));

        public async Task SetAsync<T>(string key, T snapshot) where T : SnapshotBase
        {
            if (BeforeWrite is not null) await BeforeWrite(key);
            Stored[key] = snapshot;
            if (_writes.TryRemove(key, out var written)) written.SetResult();
        }

        public Task RemoveAsync(string key)
        {
            Stored.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }
}