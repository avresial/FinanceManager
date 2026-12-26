using Bunit;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Components.Pages;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Portfolio.Components;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Components.Crud;
using FinanceManager.Components.Features.Transactions.Bonds.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Components.Features.Transactions.Components.Pages;
using FinanceManager.Components.Features.Transactions.Dividends.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Investments.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Layout;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Tests.Unit.Components.Features.Transactions;
using FinanceManager.Tests.Unit.Components.Shared;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components.Pages;

[Trait("Category", "Unit")]
public sealed class TransactionsPageTests
{
    private static readonly DateTime _oct15 = new(2026, 10, 15, 9, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime _oct14 = new(2026, 10, 14, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _oct13 = new(2026, 10, 13, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(new[] { TransactionKind.Dividend }, TransactionKind.Investment)]
    [InlineData(new[] { TransactionKind.Investment, TransactionKind.Dividend }, TransactionKind.Investment)]
    [InlineData(new[] { TransactionKind.Bond, TransactionKind.Dividend }, TransactionKind.Bond)]
    [InlineData(new[] { TransactionKind.Investment, TransactionKind.Bond }, TransactionKind.Bond)]
    public async Task KindsWithoutCash_AlwaysShowAValueHero(TransactionKind[] kinds, TransactionKind expected)
    {
        var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();

        await cut.InvokeAsync(() => cut.FindComponent<TransactionLogToolbar>().Instance.FilterChanged.InvokeAsync(new(kinds, [])));

        cut.WaitForAssertion(() => Assert.Equal(expected, cut.FindComponent<TransactionHoldingsValueHero>().Instance.Kind));
        var toggles = cut.FindAll("[aria-label='Value shown'] button");
        Assert.Equal(expected == TransactionKind.Bond ? 2 : 0, toggles.Count);
        // The chart gives the switch its room, so the section is as tall as without it.
        Assert.Equal(toggles.Count > 0, cut.Find(".fm-tx-balance").ClassList.Contains("fm-tx-balance--with-kinds"));
        if (toggles.Count == 0) return;

        toggles[1].Click();
        Assert.Equal(TransactionKind.Investment, cut.FindComponent<TransactionHoldingsValueHero>().Instance.Kind);
    }

    [Fact]
    public async Task BondsOnly_SwapsTheCashBalanceHeroForTheBondValueHero()
    {
        var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<FinanceManager.Components.Features.Transactions.Components.TransactionCashBalanceHero>()));
        Assert.Empty(cut.FindComponents<FinanceManager.Components.Features.Transactions.Components.TransactionHoldingsValueHero>());
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Bonds").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindComponents<FinanceManager.Components.Features.Transactions.Components.TransactionCashBalanceHero>());
            Assert.Equal(TransactionKind.Bond,
                Assert.Single(cut.FindComponents<FinanceManager.Components.Features.Transactions.Components.TransactionHoldingsValueHero>()).Instance.Kind);
        });
    }

    [Fact]
    public async Task Rows_RenderEachEntryWithItsAccountPageRow()
    {
        using var handler = new PageHandler((_, _) => Respond(Page(
        [
            Entry(1, _oct15, TransactionKind.Cash, accountId: 10),
            Entry(2, _oct15, TransactionKind.Bond, accountId: 20),
            Entry(3, _oct15, TransactionKind.Investment, accountId: 30),
        ], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Cash", "Bond", "Investment"],
            cut.FindAll("[data-testid='transaction-history-row']").Select(row => row.GetAttribute("data-kind"))));
        Assert.Single(cut.FindComponents<TransactionRow>());
        Assert.Single(cut.FindComponents<BondTransactionRow>());
        var investment = Assert.Single(cut.FindComponents<InvestmentTransactionRow>());
        Assert.Equal(3, investment.Instance.Transaction.Id);
        Assert.Empty(cut.FindAll("a[href*=AccountDetails]"));
    }

    [Fact]
    public async Task SearchChangeResetsCursorAndKeepsAccountFilters()
    {
        using var handler = new PageHandler((count, _) => Respond(Page([Entry(count == 3 ? 4 : 5, _oct15)], new(_oct15, TransactionKind.Cash, 5))));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        Assert.Null(toolbar.Instance.SearchText);
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Cash], ["PLN"])));
        await ScrollToEndAsync(cut);
        cut.WaitForAssertion(() => Assert.True(QueryHelpers.ParseQuery(handler.Requests.Last().Query).ContainsKey("cursorDate")));
        await cut.InvokeAsync(() => toolbar.Instance.SearchTextChanged.InvokeAsync("mixed"));
        var query = QueryHelpers.ParseQuery(handler.Requests.Last().Query);
        Assert.Equal("mixed", query["search"].ToString());
        Assert.Equal("Cash", query["kinds"].ToString());
        Assert.Equal("PLN", query["currencies"].ToString());
        Assert.False(query.ContainsKey("cursorDate"));
        Assert.Single(cut.FindAll("[data-testid='transaction-history-row']"));
    }

    [Fact]
    public async Task Title_CountsTheEntriesOfTheCurrentSelection()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)))
        {
            RangeChange = [new(TransactionKindDto.Cash, "PLN", 5m, 214), new(TransactionKindDto.Bond, null, 3m, 3)],
        };
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(217, cut.FindComponent<TransactionLogToolbar>().Instance.MatchCount));
        Assert.Equal("Cash balance", cut.Find(".fm-balance-header h2").TextContent);
        Assert.Empty(cut.FindAll("[data-testid='balance-all-transactions']"));

        handler.RangeChange = [new(TransactionKindDto.Cash, "PLN", -5m, 1)];
        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(TransactionLogFilter.None with { Direction = TransactionFlow.Out }));

        cut.WaitForAssertion(() => Assert.Equal("1 matching entry", cut.Find("[data-testid=transactions-match-status]").TextContent));
        Assert.Equal(1, cut.FindComponent<TransactionLogToolbar>().Instance.MatchCount);
        // The chart ignores the direction, so a note says it still shows all transactions.
        Assert.Contains("all transactions", cut.Find(".fm-balance-header [data-testid='balance-all-transactions']").TextContent);

        // Clearing the last filter is announced too.
        handler.RangeChange = [new(TransactionKindDto.Cash, "PLN", 5m, 214)];
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(TransactionLogFilter.None));
        cut.WaitForAssertion(() => Assert.Equal("214 entries", cut.Find("[data-testid=transactions-match-status]").TextContent));
    }

    [Fact]
    public async Task ExpandedCashRow_ShowsTheBalanceTrendAroundTheEntry()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)))
        {
            CashBalance = new([], [new(_oct14, 10m), new(_oct15, 40m)]),
        };
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForElement("[data-testid='transaction-history-row'] button");
        Assert.Empty(cut.FindAll(".feed-trend"));

        cut.Find("[data-testid='transaction-history-row'] button").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".feed-trend svg")));
    }

    [Fact]
    public async Task InsightsColumn_LoadsTheRangeChangeForTheWholeRange_AndFollowsTheFilters()
    {
        using var handler = new PageHandler((count, _) => Respond(Page([Entry(10 - count, _oct15)], new(_oct15, TransactionKind.Cash, 10 - count))));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.RangeChangeRequests));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid='range-change-empty']")));
        var feedStart = QueryHelpers.ParseQuery(handler.Requests[0].Query)["start"].ToString();
        Assert.Equal(feedStart, QueryHelpers.ParseQuery(handler.RangeChangeRequests[0].Query)["start"].ToString());

        // Loading another page of the list does not change the range, so the card is not asked again.
        await ScrollToEndAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        Assert.Single(handler.RangeChangeRequests);

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Bond], ["EUR"])));
        await cut.InvokeAsync(() => toolbar.Instance.SearchTextChanged.InvokeAsync("edo"));

        cut.WaitForAssertion(() => Assert.Equal(3, handler.RangeChangeRequests.Count));
        var feedQuery = QueryHelpers.ParseQuery(handler.Requests[^1].Query);
        var query = QueryHelpers.ParseQuery(handler.RangeChangeRequests[^1].Query);
        Assert.Equal(feedQuery["start"].ToString(), query["start"].ToString());
        Assert.Equal(feedQuery["end"].ToString(), query["end"].ToString());
        Assert.Equal("Bond", query["kinds"].ToString());
        Assert.Equal("EUR", query["currencies"].ToString());

        // The Top movers card follows the same query as the feed and the Range change card, once per selection.
        cut.WaitForAssertion(() => Assert.Equal(3, handler.TopMoversRequests.Count));
        var moversQuery = QueryHelpers.ParseQuery(handler.TopMoversRequests[^1].Query);
        Assert.Equal((feedQuery["start"].ToString(), feedQuery["end"].ToString(), "Bond", "EUR", "edo"),
            (moversQuery["start"].ToString(), moversQuery["end"].ToString(), moversQuery["kinds"].ToString(), moversQuery["currencies"].ToString(), moversQuery["search"].ToString()));
        Assert.Equal("edo", query["search"].ToString());
        Assert.False(query.ContainsKey("cursorDate"));
    }

    [Fact]
    public async Task QueryString_PrefillsSearchAndRange()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?search=netflix&range=1m");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        var query = QueryHelpers.ParseQuery(Assert.Single(handler.Requests).Query);
        Assert.Equal("netflix", query["search"].ToString());
        var start = ParseDate(query["start"]!);
        Assert.True(start > DateTime.UtcNow.AddMonths(-2), "range=1m starts one month back, not at the default three");
        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        Assert.Equal("netflix", toolbar.Instance.SearchText);
        Assert.Equal("1M", cut.FindComponent<TransactionBalanceRange>().Instance.SelectedRange);
    }

    [Theory]
    [InlineData("out", TransactionFlow.Out, "Out")]
    [InlineData(" IN ", TransactionFlow.In, "In")]
    public async Task QueryString_Direction_OpensTheListOnThatDirection(string value, TransactionFlow expected, string sent)
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/Transactions?direction={Uri.EscapeDataString(value)}&currency=pln");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        var query = QueryHelpers.ParseQuery(Assert.Single(handler.Requests).Query);
        Assert.Equal(sent, query["direction"].ToString());
        Assert.Equal(["PLN"], query["currencies"].ToArray());
        var filter = cut.FindComponent<TransactionLogToolbar>().Instance.Filter;
        Assert.Equal((expected, true), (filter.Direction!.Value, filter.IsActive));
    }

    [Theory]
    [InlineData("sideways")]
    [InlineData("0")]
    [InlineData("")]
    public async Task QueryString_UnknownDirection_ListsBothDirections(string value)
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/Transactions?direction={value}");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        Assert.False(QueryHelpers.ParseQuery(Assert.Single(handler.Requests).Query).ContainsKey("direction"));
        Assert.Null(cut.FindComponent<TransactionLogToolbar>().Instance.Filter.Direction);
    }

    [Fact]
    public async Task PickingADirection_ReloadsFromTheFirstPage_AndClearFiltersResetsIt()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        using var handler = new PageHandler((count, _) => Respond(count switch
        {
            1 => Page([Entry(5, _oct15), Entry(3, _oct14)], cursor),
            2 => Page([], null),
            _ => Page([Entry(4, _oct15)], null),
        }));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid='transaction-history-row']").Count));

        cut.Find("[data-testid=transactions-filter-button]").Click();
        cut.FindAll("[data-testid='transactions-direction-filter'] button").Single(item => item.TextContent.Trim() == "Out").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-clear-filters']")));
        var filtered = QueryHelpers.ParseQuery(handler.Requests[1].Query);
        Assert.Equal("Out", filtered["direction"].ToString());
        Assert.False(filtered.ContainsKey("cursorDate"));
        cut.WaitForAssertion(() => Assert.Equal(2, handler.RangeChangeRequests.Count));
        Assert.Equal("Out", QueryHelpers.ParseQuery(handler.RangeChangeRequests[1].Query)["direction"].ToString());

        cut.Find("[data-testid='transactions-clear-filters']").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        Assert.False(QueryHelpers.ParseQuery(handler.Requests[2].Query).ContainsKey("direction"));
        cut.WaitForAssertion(() => Assert.Equal(3, handler.RangeChangeRequests.Count));
        Assert.False(QueryHelpers.ParseQuery(handler.RangeChangeRequests[2].Query).ContainsKey("direction"));
        Assert.Null(cut.FindComponent<TransactionLogToolbar>().Instance.Filter.Direction);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangingAFilter_KeepsThePreviousRowsAsStale_UntilTheNewPageArrivesOrFails(bool succeeds)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count == 1 ? Respond(Page([Entry(5, _oct15), Entry(3, _oct14)], null)) : pending.Task);
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal([5L, 3L], EntryIds(cut)));
        Assert.Empty(cut.FindAll("[data-testid='transactions-list'].fm-stale"));

        cut.Find("[data-testid=transactions-filter-button]").Click();
        cut.FindAll("[data-testid='transactions-direction-filter'] button").Single(item => item.TextContent.Trim() == "Out").Click();

        // The rows hold the page's height, but cannot be used and are announced as busy.
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        var list = cut.Find("[data-testid='transactions-list'].fm-stale");
        Assert.True(list.HasAttribute("inert"));
        Assert.Equal("true", list.GetAttribute("aria-busy"));
        Assert.Equal([5L, 3L], EntryIds(cut));
        Assert.Empty(cut.FindAll("[data-testid='transactions-loading']"));

        pending.SetResult(succeeds ? JsonResponse(Page([Entry(4, _oct15)], null)) : new HttpResponseMessage(HttpStatusCode.InternalServerError));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(succeeds ? [4L] : [], EntryIds(cut));
            Assert.Equal(succeeds ? 0 : 1, cut.FindAll("[data-testid='transactions-error']").Count);
            Assert.Empty(cut.FindAll("[data-testid='transactions-list'].fm-stale"));
        });
    }

    [Fact]
    public async Task QueryString_From_OpensACustomRangeReachingBackToThatDay()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?search=rent&from=2024-02-29");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        var query = QueryHelpers.ParseQuery(Assert.Single(handler.Requests).Query);
        Assert.Equal(new DateTime(2024, 2, 29), ParseDate(query["start"]!).Date);
        var range = cut.FindComponent<TransactionBalanceRange>();
        Assert.Equal("Custom", range.Instance.SelectedRange);
        Assert.Equal(new DateTime(2024, 2, 29), range.Instance.CustomDateRange!.Start);
    }

    [Fact]
    public async Task QueryString_InvalidFrom_KeepsTheDefault()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?from=yesterday");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        Assert.Equal("3M", cut.FindComponent<TransactionBalanceRange>().Instance.SelectedRange);
    }

    [Fact]
    public async Task QueryString_UnknownRange_KeepsTheDefault()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?range=forever");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        Assert.Equal("3M", cut.FindComponent<TransactionBalanceRange>().Instance.SelectedRange);
    }

    [Fact]
    public async Task FirstPage_RendersRowsGroupedByDay_NewestFirst()
    {
        using var handler = new PageHandler((_, _) => Respond(Page(
            [Entry(5, _oct15), Entry(4, _oct15), Entry(3, _oct14, TransactionKind.Bond)], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() =>
        {
            var days = cut.FindAll("[data-testid='transactions-day']");
            Assert.Equal(2, days.Count);
            Assert.Contains("15 Oct", days[0].QuerySelector(".mud-card-header")!.TextContent);
            Assert.Equal(2, days[0].QuerySelectorAll("[data-testid='transaction-history-row']").Length);
            Assert.Contains("14 Oct", days[1].QuerySelector(".mud-card-header")!.TextContent);
            Assert.Single(days[1].QuerySelectorAll("[data-testid='transaction-history-row']"));
        });
        var request = Assert.Single(handler.Requests);
        var query = QueryHelpers.ParseQuery(request.Query);
        Assert.Equal("/api/TransactionLog/ItemsPage/7", request.AbsolutePath);
        Assert.Equal(TransactionsPage.PageSize.ToString(CultureInfo.InvariantCulture), query["pageSize"].ToString());
        Assert.False(query.ContainsKey("cursorDate"));
        Assert.False(CanLoadMore(cut));
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-end']"));
    }

    [Fact]
    public async Task DayHeaders_ShowTheNetPerCurrencyAndBondUnits()
    {
        using var handler = new PageHandler((_, _) => Respond(Page(
        [
            Entry(5, _oct15),
            Entry(4, _oct15, TransactionKind.Bond),
            Entry(3, _oct15, TransactionKind.Investment),
            Entry(2, _oct14),
        ], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() =>
        {
            var nets = cut.FindAll("[data-testid='transactions-day-net']");
            Assert.Equal(2, nets.Count);
            // Cash -12.50 PLN plus a 2 x 10 PLN buy, and the bond's 25 units.
            Assert.Equal("-32.50 PLN · +25 units", NetFigures(nets[0]));
            Assert.Equal("+25.00 PLN", NetFigures(nets[1]));
            Assert.All(nets, net => Assert.Equal("false", net.GetAttribute("data-partial")));
        });
    }

    [Fact]
    public async Task DayHeaders_MarkTheDayALoadMoreCanContinue_UntilItIsLoaded()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        using var handler = new PageHandler((count, _) => Respond(count == 1
            ? Page([Entry(5, _oct15), Entry(4, _oct15), Entry(3, _oct14)], cursor)
            : Page([Entry(2, _oct14), Entry(1, _oct13)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() =>
        {
            var nets = cut.FindAll("[data-testid='transactions-day-net']");
            Assert.Equal(["false", "true"], nets.Select(net => net.GetAttribute("data-partial")));
            Assert.Equal("-12.50 PLN so far", NetFigures(nets[1]));
            Assert.Contains("may not be loaded yet", nets[1].TextContent);
        });

        await ScrollToEndAsync(cut);

        cut.WaitForAssertion(() =>
        {
            var nets = cut.FindAll("[data-testid='transactions-day-net']");
            Assert.Equal(3, nets.Count);
            Assert.All(nets, net => Assert.Equal("false", net.GetAttribute("data-partial")));
            Assert.Equal("+12.50 PLN", NetFigures(nets[1]));
        });
    }

    [Fact]
    public async Task Rows_KeepTheirEntryIds()
    {
        using var handler = new PageHandler((_, _) => Respond(Page(
            [Entry(5, _oct15, TransactionKind.Cash, accountId: 11), Entry(4, _oct15, TransactionKind.Investment, accountId: 12)], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() =>
        {
            var entryIds = cut.FindComponents<TransactionHistoryRow>().Select(row => row.Instance.Item.EntryId).ToList();
            Assert.Equal([5L, 4L], entryIds);
        });
    }

    [Fact]
    public async Task LoadMore_AppendsNextPageUsingCursor_WithoutDuplicates()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        using var handler = new PageHandler((count, _) => Respond(count == 1
            ? Page([Entry(5, _oct15), Entry(4, _oct15), Entry(3, _oct14)], cursor)
            : Page([Entry(2, _oct14), Entry(1, _oct13)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[data-testid='transaction-history-row']").Count));

        await ScrollToEndAsync(cut);

        cut.WaitForAssertion(() =>
        {
            var entryIds = cut.FindComponents<TransactionHistoryRow>().Select(row => row.Instance.Item.EntryId).ToList();
            Assert.Equal(5, entryIds.Count);
            Assert.Equal(entryIds.Count, entryIds.Distinct().Count());
            // Oct 14 continues across the page boundary: still a single day group.
            Assert.Equal(3, cut.FindAll("[data-testid='transactions-day']").Count);
            Assert.False(CanLoadMore(cut));
        });
        var query = QueryHelpers.ParseQuery(handler.Requests[1].Query);
        Assert.Equal(cursor.Date, ParseDate(query["cursorDate"]!));
        Assert.Equal("Cash", query["cursorKind"].ToString());
        Assert.Equal("3", query["cursorEntryId"].ToString());
        Assert.Equal(handler.Requests[0].Query.Split('&')[0], handler.Requests[1].Query.Split('&')[0]);
    }

    [Fact]
    public async Task ReachingTheEnd_ShowsSkeletonRows_AndEachPageGetsItsOwnTrigger()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        var second = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count switch
        {
            1 => Respond(Page([Entry(5, _oct15)], cursor)),
            2 => second.Task,
            _ => Respond(Page([Entry(1, _oct13)], null)),
        });
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.True(CanLoadMore(cut)));
        Assert.Empty(cut.FindAll("[data-testid='transactions-loading-more']"));

        var loading = ScrollToEndAsync(cut);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-loading-more']")));
        Assert.False(CanLoadMore(cut));
        // Only the announcement is text, and it sits in the live region; the skeletons are silent.
        Assert.NotNull(cut.Find("[role='status'] > .visually-hidden[data-testid='transactions-loading-more']"));
        var skeletons = cut.Find(".fm-tx-next-rows--loading[aria-hidden='true']");
        Assert.Equal(TransactionsPage.NextRowCount, skeletons.QuerySelectorAll(".feed-entry").Length);
        Assert.Empty(cut.FindAll("[data-testid='transactions-list'] [role='progressbar']"));

        second.SetResult(JsonResponse(Page([Entry(3, _oct14)], new(_oct14, TransactionKind.Cash, 3))));
        await loading;
        cut.WaitForAssertion(() => Assert.True(CanLoadMore(cut)));
        await ScrollToEndAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal([5L, 3L, 1L], EntryIds(cut)));
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-end']"));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Theory]
    [InlineData(1, TransactionsPage.NextRowCount - 1)]
    [InlineData(TransactionsPage.NextRowCount, 0)]
    public async Task LastPage_KeepsTheSpaceOfTheSkeletonsItDidNotFill(int lastPageCount, int expectedHiddenRows)
    {
        var cursor = new TransactionLogCursor(_oct15, TransactionKind.Cash, 99);
        using var handler = new PageHandler((count, _) => Respond(count == 1
            ? Page([Entry(99, _oct15)], cursor)
            : Page([.. Enumerable.Range(1, lastPageCount).Select(id => Entry(id, _oct13))], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        // The space is there before the load starts, so starting one does not change the page's length either.
        cut.WaitForAssertion(() => Assert.Equal(TransactionsPage.NextRowCount, FooterRows(cut)));
        Assert.Empty(cut.FindAll(".fm-tx-next-rows--loading"));

        await ScrollToEndAsync(cut);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-end']")));
        Assert.Equal(expectedHiddenRows, FooterRows(cut));
        Assert.Empty(cut.FindAll(".fm-tx-next-rows--loading"));
    }

    [Fact]
    public async Task ChangingRange_ResetsPagingAndRequestsFromTheStart()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        using var handler = new PageHandler((count, _) => Respond(count switch
        {
            1 => Page([Entry(5, _oct15), Entry(3, _oct14)], cursor),
            2 => Page([Entry(2, _oct14)], cursor),
            _ => Page([Entry(9, _oct13)], null),
        }));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid='transaction-history-row']").Count));
        await ScrollToEndAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[data-testid='transaction-history-row']").Count));

        var range = cut.FindComponent<TransactionBalanceRange>();
        await cut.InvokeAsync(() => range.Instance.SelectedRangeChanged.InvokeAsync("1M"));

        cut.WaitForAssertion(() =>
        {
            var entryIds = cut.FindComponents<TransactionHistoryRow>().Select(row => row.Instance.Item.EntryId).ToList();
            Assert.Equal([9L], entryIds);
        });
        Assert.Equal(3, handler.Requests.Count);
        var first = QueryHelpers.ParseQuery(handler.Requests[0].Query);
        var reset = QueryHelpers.ParseQuery(handler.Requests[2].Query);
        Assert.False(reset.ContainsKey("cursorDate"));
        Assert.True(ParseDate(reset["start"]!) > ParseDate(first["start"]!), "1M starts later than the default 3M range");
        Assert.Equal(DateTimeKind.Utc, ParseDate(reset["start"]!).Kind);
    }

    [Fact]
    public async Task CustomRange_RequestsThePickedDaysInclusively()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct13)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        var range = cut.FindComponent<TransactionBalanceRange>();
        await cut.InvokeAsync(() => range.Instance.CustomDateRangeChanged.InvokeAsync(
            new DateRange(new DateTime(2026, 1, 1), new DateTime(2026, 1, 31))));

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        var query = QueryHelpers.ParseQuery(handler.Requests[1].Query);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), ParseDate(query["start"]!));
        Assert.Equal(new DateTime(2026, 1, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9_999_999), ParseDate(query["end"]!));
    }

    [Fact]
    public async Task CustomRangePicker_MarksTheDaysWithTransactions_OfTheCurrentFilters()
    {
        // Two days of the month the picker opens on, clear of its edges, where a neighbouring month shows the same day.
        var month = new DateOnly(DateTime.Now.Year, DateTime.Now.Month, 1);
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct13)], null))) { Days = [month.AddDays(11), month.AddDays(14)] };
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));
        Assert.Empty(handler.DaysRequests);

        await cut.Find("[aria-label='Custom dates']").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Equal(["12", "15"], cut.FindAll(".fm-tx-day").Select(day => day.TextContent.Trim())));
        Assert.Equal("Days with transactions", cut.Find(".fm-tx-day-legend").TextContent.Trim());
        var query = QueryHelpers.ParseQuery(Assert.Single(handler.DaysRequests).Query);
        Assert.Equal(DateTime.MinValue, ParseDate(query["start"]!));
        Assert.True(ParseDate(query["end"]!) <= DateTime.UtcNow, "Later transactions are not listed, so their days are not marked");
        Assert.False(query.ContainsKey("search"));

        // Another filter: its own days replace the marked ones, and the legend says they are only the matching ones.
        await cut.InvokeAsync(() => cut.FindComponent<MudDateRangePicker>().Instance.CloseAsync(submit: false));
        handler.Days = [month.AddDays(17)];
        await cut.InvokeAsync(() => cut.FindComponent<TransactionLogToolbar>().Instance.SearchTextChanged.InvokeAsync("rent"));
        await cut.Find("[aria-label='Custom dates']").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Equal(["18"], cut.FindAll(".fm-tx-day").Select(day => day.TextContent.Trim())));
        Assert.Equal("Days with matching transactions", cut.Find(".fm-tx-day-legend").TextContent.Trim());
        Assert.Equal("rent", QueryHelpers.ParseQuery(handler.DaysRequests[^1].Query)["search"].ToString());
    }

    [Fact]
    public async Task CustomRangePicker_StillOpens_WhenTheDaysFailToLoad()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct13)], null))) { Days = null };
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        await cut.Find("[aria-label='Custom dates']").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Single(handler.DaysRequests));
        Assert.NotEmpty(cut.FindAll(".mud-picker-calendar-day"));
        Assert.Empty(cut.FindAll(".fm-tx-day"));
        Assert.NotNull(cut.Find(".fm-tx-day-legend-empty"));
    }

    [Fact]
    public async Task ResponseOfASupersededRange_IsNotShown()
    {
        var firstResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count == 1
            ? firstResponse.Task
            : Respond(Page([Entry(9, _oct13)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        var range = cut.FindComponent<TransactionBalanceRange>();
        await cut.InvokeAsync(() => range.Instance.SelectedRangeChanged.InvokeAsync("1M"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));

        firstResponse.SetResult(JsonResponse(Page([Entry(1, _oct15), Entry(2, _oct15)], null)));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        var entryIds = cut.FindComponents<TransactionHistoryRow>().Select(row => row.Instance.Item.EntryId).ToList();
        Assert.Equal([9L], entryIds);
    }

    [Fact]
    public async Task SlowFirstPage_WithNothingPainted_ShowsTheSkeletonOnlyAfterADelay()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => pending.Task);
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        // Blank at first, so a fast load never flashes the skeleton; neither the empty state nor rows show meanwhile.
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-loading']"));
        Assert.Empty(cut.FindAll(".mud-skeleton"));
        Assert.Empty(cut.FindAll("[data-testid='transactions-empty']"));
        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll("[data-testid='transactions-loading'] .mud-skeleton"));
            Assert.Empty(cut.FindAll("[data-testid='transaction-history-row']"));
        }, TimeSpan.FromSeconds(5));
        pending.SetResult(JsonResponse(Page([Entry(1, _oct15)], null)));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='transactions-loading']")));
    }

    [Fact]
    public async Task FastFirstPage_NeverShowsTheSkeleton()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        await Task.Delay(TimeSpan.FromSeconds(1.5), Xunit.TestContext.Current.CancellationToken);
        Assert.Empty(cut.FindAll(".mud-skeleton"));
    }

    [Fact]
    public async Task RepeatVisit_PaintsTheLastFirstPage_ThenShowsTheRefreshedOne()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(5, _oct15), Entry(3, _oct14, TransactionKind.Bond)], null));
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => pending.Task);
        await using var context = CreateContext(handler, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        // Painted from the snapshot while the request is still out: rows at once, no loading state at all.
        Assert.Equal([5L, 3L], EntryIds(cut));
        Assert.Empty(cut.FindAll("[data-testid='transactions-loading']"));
        Assert.Single(handler.Requests);

        pending.SetResult(JsonResponse(Page([Entry(6, _oct15), Entry(5, _oct15), Entry(3, _oct14, TransactionKind.Bond)], null)));
        cut.WaitForAssertion(() => Assert.Equal([6L, 5L, 3L], EntryIds(cut)));
        cut.WaitForAssertion(() => Assert.Equal(2, snapshots.WritesFor("transactions-first-page:v1:7")));
    }

    [Fact]
    public async Task RepeatVisit_WithAnUnchangedPage_KeepsThePaintedRows_AndDoesNotRewriteTheSnapshot()
    {
        var snapshots = new JsonSnapshotService();
        var page = Page([Entry(5, _oct15), Entry(4, _oct15, TransactionKind.Investment)], null);
        await VisitOnce(snapshots, page);
        using var handler = new PageHandler((_, _) => Respond(page));
        await using var context = CreateContext(handler, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(handler.Requests));
        Assert.Equal([5L, 4L], EntryIds(cut));
        Assert.Equal(1, snapshots.WritesFor("transactions-first-page:v1:7"));
    }

    [Fact]
    public async Task RepeatVisit_WithOtherFilters_DoesNotPaintTheStoredPage()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(5, _oct15)], null));
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => pending.Task);
        await using var context = CreateContext(handler, snapshots: snapshots);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?search=rent");

        var cut = context.Render<TransactionsPage>();

        Assert.Empty(cut.FindAll("[data-testid='transaction-history-row']"));
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-loading']"));
        pending.SetResult(JsonResponse(Page([Entry(8, _oct15)], null)));
        cut.WaitForAssertion(() => Assert.Equal([8L], EntryIds(cut)));
    }

    [Theory]
    [InlineData("/Transactions?direction=in", "/Transactions?direction=out")]
    [InlineData("/Transactions?direction=in", "/Transactions")]
    [InlineData("/Transactions", "/Transactions?direction=out")]
    public async Task RepeatVisit_WithAnotherDirection_DoesNotPaintTheStoredPage(string firstUri, string secondUri)
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(5, _oct15)], null), firstUri);
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => pending.Task);
        await using var context = CreateContext(handler, snapshots: snapshots);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo(secondUri);

        var cut = context.Render<TransactionsPage>();

        Assert.Empty(cut.FindAll("[data-testid='transaction-history-row']"));
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-loading']"));
        pending.SetResult(JsonResponse(Page([Entry(8, _oct15)], null)));
        cut.WaitForAssertion(() => Assert.Equal([8L], EntryIds(cut)));
    }

    [Fact]
    public async Task RepeatVisit_WithSameDirection_PaintsTheStoredPage_AndLoadMoreKeepsDirection()
    {
        var snapshots = new JsonSnapshotService();
        var cursor = new TransactionLogCursor(_oct15, TransactionKind.Cash, 5);
        var firstPage = Page([Entry(5, _oct15)], cursor);
        await VisitOnce(snapshots, firstPage, "/Transactions?direction=out");
        var refresh = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count == 1 ? refresh.Task : Respond(Page([Entry(4, _oct14)], null)));
        await using var context = CreateContext(handler, snapshots: snapshots);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?direction=out");

        var cut = context.Render<TransactionsPage>();

        Assert.Equal([5L], EntryIds(cut));
        Assert.Empty(cut.FindAll("[data-testid='transactions-loading']"));
        Assert.Equal("Out", QueryHelpers.ParseQuery(Assert.Single(handler.Requests).Query)["direction"].ToString());

        refresh.SetResult(JsonResponse(firstPage));
        cut.WaitForAssertion(() => Assert.True(CanLoadMore(cut)));
        await ScrollToEndAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal([5L, 4L], EntryIds(cut)));
        var loadMoreQuery = QueryHelpers.ParseQuery(handler.Requests[1].Query);
        Assert.Equal("Out", loadMoreQuery["direction"].ToString());
        Assert.Equal("5", loadMoreQuery["cursorEntryId"].ToString());
    }

    [Fact]
    public async Task PaintedPage_MarksTheLastDayPartial_AndWaitsForTheFreshCursorToLoadMore()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(5, _oct15)], new(_oct15, TransactionKind.Cash, 5)));
        var refresh = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var freshCursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 4);
        using var handler = new PageHandler((count, _) => count == 1 ? refresh.Task : Respond(Page([Entry(1, _oct13)], null)));
        await using var context = CreateContext(handler, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        var paintedNet = cut.Find("[data-testid='transactions-day-net']");
        Assert.Equal("true", paintedNet.GetAttribute("data-partial"));
        Assert.EndsWith("so far", NetFigures(paintedNet));
        Assert.False(CanLoadMore(cut));
        Assert.Single(handler.Requests);

        refresh.SetResult(JsonResponse(Page([Entry(6, _oct15), Entry(4, _oct14)], freshCursor)));
        cut.WaitForAssertion(() => Assert.True(CanLoadMore(cut)));
        await ScrollToEndAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal([6L, 4L, 1L], EntryIds(cut)));
        Assert.All(cut.FindAll("[data-testid='transactions-day-net']"), net => Assert.Equal("false", net.GetAttribute("data-partial")));
        var query = QueryHelpers.ParseQuery(handler.Requests[1].Query);
        Assert.Equal(freshCursor.Date, ParseDate(query["cursorDate"]!));
        Assert.Equal("4", query["cursorEntryId"].ToString());
    }

    [Fact]
    public async Task RefreshOfAPaintedPage_SupersededByAFilterChange_NeitherShowsNorSavesItsResponse()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(5, _oct15)], null));
        var slowRefresh = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count == 1 ? slowRefresh.Task : Respond(Page([Entry(9, _oct13)], null)));
        await using var context = CreateContext(handler, snapshots: snapshots);
        var cut = context.Render<TransactionsPage>();
        Assert.Equal([5L], EntryIds(cut));

        await cut.InvokeAsync(() => cut.FindComponent<TransactionBalanceRange>().Instance.SelectedRangeChanged.InvokeAsync("1M"));
        cut.WaitForAssertion(() => Assert.Equal([9L], EntryIds(cut)));
        slowRefresh.SetResult(JsonResponse(Page([Entry(7, _oct15)], null)));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal([9L], EntryIds(cut));
        Assert.Equal(2, snapshots.WritesFor("transactions-first-page:v1:7"));
    }

    [Fact]
    public async Task ReloadAfterTheUsersOwnChange_NeverPaintsThePageFromBeforeIt()
    {
        var reload = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count == 1 ? Respond(Page([Entry(5, _oct15)], null)) : reload.Task);
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal([5L], EntryIds(cut)));

        // What a row publishes after a successful edit or delete.
        await cut.InvokeAsync(() => context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync());

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        Assert.Empty(cut.FindAll("[data-testid='transaction-history-row']"));
        reload.SetResult(JsonResponse(Page([Entry(8, _oct15)], null)));
        cut.WaitForAssertion(() => Assert.Equal([8L], EntryIds(cut)));
    }

    [Fact]
    public async Task VisitAfterAChangeInAnEarlierSession_DoesNotPaintThePageFromBeforeIt()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(5, _oct15)], null));
        // An import, then a reload of the app (or another tab): a new session that never saw the change.
        using (var importHandler = new PageHandler((_, _) => Respond(Page([], null))))
        await using (var importSession = CreateContext(importHandler, snapshots: snapshots))
            await importSession.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync();
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => pending.Task);
        await using var context = CreateContext(handler, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        Assert.Empty(cut.FindAll("[data-testid='transaction-history-row']"));
        pending.SetResult(JsonResponse(Page([Entry(5, _oct15), Entry(2, _oct14)], null)));
        cut.WaitForAssertion(() => Assert.Equal([5L, 2L], EntryIds(cut)));
    }

    [Fact]
    public async Task VisitAfterAChangeMadeElsewhere_DoesNotPaintThePageFromBeforeIt()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(5, _oct15)], null));
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => pending.Task);
        await using var context = CreateContext(handler, snapshots: snapshots);
        // An import (or a dividend saved on Portfolio) publishes while the Transactions page is not open.
        await context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync();

        var cut = context.Render<TransactionsPage>();

        Assert.Empty(cut.FindAll("[data-testid='transaction-history-row']"));
        pending.SetResult(JsonResponse(Page([Entry(5, _oct15), Entry(2, _oct14)], null)));
        cut.WaitForAssertion(() => Assert.Equal([5L, 2L], EntryIds(cut)));
    }

    [Fact]
    public async Task FailedRefreshBehindAPaintedPage_KeepsTheRowsUnderANotice_AndHoldsLoadMoreUntilARetrySucceeds()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(5, _oct15)], new(_oct15, TransactionKind.Cash, 5)));
        var freshCursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 4);
        using var handler = new PageHandler((count, _) => count switch
        {
            1 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
            2 => Respond(Page([Entry(6, _oct15), Entry(4, _oct14)], freshCursor)),
            _ => Respond(Page([Entry(1, _oct13)], null)),
        });
        await using var context = CreateContext(handler, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Couldn't refresh", cut.Find("[data-testid='transactions-refresh-error']").TextContent));
        Assert.Equal([5L], EntryIds(cut));
        Assert.Empty(cut.FindAll("[data-testid='transactions-error']"));
        // The painted cursor may no longer match the data, so nothing more loads until the retry.
        Assert.False(CanLoadMore(cut));
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-load-more-held']"));

        await cut.InvokeAsync(() => cut.Find("[data-testid='transactions-refresh-error'] button").Click());

        cut.WaitForAssertion(() => Assert.Equal([6L, 4L], EntryIds(cut)));
        Assert.Empty(cut.FindAll("[data-testid='transactions-refresh-error']"));
        cut.WaitForAssertion(() => Assert.True(CanLoadMore(cut)));
        await ScrollToEndAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal([6L, 4L, 1L], EntryIds(cut)));
        Assert.Equal("4", QueryHelpers.ParseQuery(handler.Requests[2].Query)["cursorEntryId"].ToString());
    }

    [Fact]
    public async Task PaintedBondAndInvestmentRows_StillGetTheirDetailsAndValuations()
    {
        var snapshots = new JsonSnapshotService();
        var page = Page([Entry(5, _oct15, TransactionKind.Bond), Entry(4, _oct15, TransactionKind.Investment)], new(_oct15, TransactionKind.Investment, 4));
        await VisitOnce(snapshots, page);
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => pending.Task);
        using var services = new PageHandler((_, uri) => Task.FromResult(uri.AbsolutePath.Contains("TransactionValuations")
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create<IReadOnlyList<InvestmentTransactionValuationDto>>([new(4, 10m, 20m, 13m, 26m, 6m, 30m, "PLN", false, true)])
            }
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var forms = new RecordingHttpHandler();
        await using var context = CreateContext(handler, services, formsHandler: forms, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        // The feed request is still out, yet the painted rows already loaded their valuation and asked for their bond definition.
        cut.WaitForAssertion(() => Assert.Equal(26m, cut.FindComponent<InvestmentTransactionRow>().Instance.Valuation?.CurrentValuation));
        Assert.Contains(forms.Requests, request => request.PathAndQuery == "/api/BondDetails/1");
        Assert.Single(handler.Requests);
        pending.SetResult(JsonResponse(page));
        // An unchanged refresh keeps the painted rows and their valuations.
        cut.WaitForAssertion(() => Assert.True(CanLoadMore(cut)));
        Assert.Equal(26m, cut.FindComponent<InvestmentTransactionRow>().Instance.Valuation?.CurrentValuation);
    }

    [Fact]
    public async Task ChangedRefresh_DropsThePaintedRowsLateValuation_InFavourOfTheFreshOne()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([Entry(4, _oct15, TransactionKind.Investment)], null));
        var feed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => feed.Task);
        var paintedValuation = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var services = new PageHandler((count, _) => count == 1 ? paintedValuation.Task : Task.FromResult(Valuation(4, 26m)));
        await using var context = CreateContext(handler, services, snapshots: snapshots);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(services.Requests));

        // The fresh page differs (a new row) but still holds purchase 4, so both pages value it.
        feed.SetResult(JsonResponse(Page([Entry(5, _oct15), Entry(4, _oct15, TransactionKind.Investment)], null)));
        cut.WaitForAssertion(() => Assert.Equal(26m, cut.FindComponent<InvestmentTransactionRow>().Instance.Valuation?.CurrentValuation));
        paintedValuation.SetResult(Valuation(4, 20m));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(26m, cut.FindComponent<InvestmentTransactionRow>().Instance.Valuation?.CurrentValuation);
    }

    private static HttpResponseMessage Valuation(long transactionId, decimal currentValuation) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create<IReadOnlyList<InvestmentTransactionValuationDto>>(
            [new(transactionId, 10m, 20m, currentValuation / 2, currentValuation, 6m, 30m, "PLN", false, true)])
    };

    private static async Task VisitOnce(JsonSnapshotService snapshots, TransactionLogItemsPageDto page, string? uri = null)
    {
        using var handler = new PageHandler((_, _) => Respond(page));
        await using var context = CreateContext(handler, snapshots: snapshots);
        if (uri is not null)
            context.Services.GetRequiredService<NavigationManager>().NavigateTo(uri);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(1, snapshots.WritesFor("transactions-first-page:v1:7")));
    }

    private static List<long> EntryIds(IRenderedComponent<TransactionsPage> cut) =>
        [.. cut.FindComponents<TransactionHistoryRow>().Select(row => row.Instance.Item.EntryId)];

    [Fact]
    public async Task EmptyRange_ShowsEmptyState()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("No transactions in this range", cut.Find("[data-testid='transactions-empty']").TextContent);
            Assert.Empty(cut.FindAll("[data-testid='transactions-day']"));
            Assert.False(CanLoadMore(cut));
        });
    }

    [Theory]
    [InlineData(TransactionKind.Cash)]
    [InlineData(TransactionKind.Dividend)]
    public async Task EmptyDefaultRange_OffersTheLatestOlderEntry_AndWidensOnlyOnClick(TransactionKind kind)
    {
        var olderDay = DateTime.UtcNow.Date.AddMonths(-6);
        var older = Entry(1, olderDay.AddHours(9), kind);
        using var handler = new PageHandler(
            (count, _) => Respond(Page(count == 1 ? [] : [older], null)),
            olderEntries: () => Respond(Page([older], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal($"Show from {DateFormatter.Format(olderDay)}",
            cut.Find("[data-testid='transactions-show-older']").TextContent.Trim()));
        var range = cut.FindComponent<TransactionBalanceRange>();
        Assert.Equal("3M", range.Instance.SelectedRange);
        var originalQuery = QueryHelpers.ParseQuery(Assert.Single(handler.Requests).Query);
        var olderQuery = QueryHelpers.ParseQuery(Assert.Single(handler.OlderRequests).Query);
        Assert.Equal(ParseDate(originalQuery["start"]!).AddTicks(-1), ParseDate(olderQuery["end"]!));
        Assert.False(olderQuery.ContainsKey("kinds"));
        Assert.False(olderQuery.ContainsKey("currencies"));
        Assert.False(olderQuery.ContainsKey("search"));
        Assert.False(olderQuery.ContainsKey("direction"));
        Assert.False(olderQuery.ContainsKey("labels"));
        Assert.Equal(0, handler.ExistsRequests);

        cut.Find("[data-testid='transactions-show-older']").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        Assert.Equal("Custom", range.Instance.SelectedRange);
        Assert.Equal(olderDay, range.Instance.CustomDateRange!.Start);
        Assert.Equal(DateTime.UtcNow.Date, range.Instance.CustomDateRange!.End);
        Assert.Equal(2, handler.Requests.Count);
        var widenedQuery = QueryHelpers.ParseQuery(handler.Requests[1].Query);
        Assert.Equal(olderDay, ParseDate(widenedQuery["start"]!));
        Assert.Single(handler.OlderRequests);
    }

    [Theory]
    [InlineData("?range=3M")]
    [InlineData("?from=2024-02-29")]
    [InlineData("?currency=PLN")]
    [InlineData("?search=rent")]
    [InlineData("?direction=in")]
    [InlineData("?direction=out")]
    [InlineData("?label=Rent")]
    public async Task EmptyRangeWithAnExplicitRangeOrFilter_DoesNotLookForOlderEntries(string query)
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)),
            olderEntries: () => Respond(Page([Entry(1, _oct13)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/Transactions{query}");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-empty']")));
        Assert.Single(handler.Requests);
        Assert.Empty(handler.OlderRequests);
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
    }

    [Fact]
    public async Task PickingDirectionOnEmptyDefaultRange_HidesShowOlderEntriesWithoutProbing_AndClearingFiltersRestoresIt()
    {
        var olderDay = DateTime.UtcNow.Date.AddMonths(-6);
        var older = Entry(1, olderDay.AddHours(9));
        using var handler = new PageHandler((_, _) => Respond(Page([], null)),
            olderEntries: () => Respond(Page([older], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transactions-show-older']")));

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([], [], TransactionFlow.Out)));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-clear-filters']")));
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Single(handler.OlderRequests);

        cut.Find("[data-testid='transactions-clear-filters']").Click();

        cut.WaitForAssertion(() => Assert.Equal($"Show from {DateFormatter.Format(olderDay)}",
            cut.Find("[data-testid='transactions-show-older']").TextContent.Trim()));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(2, handler.OlderRequests.Count);
    }

    [Fact]
    public async Task PickingLabelOnEmptyDefaultRange_HidesShowOlderEntriesWithoutProbing_AndClearingFiltersRestoresIt()
    {
        var olderDay = DateTime.UtcNow.Date.AddMonths(-6);
        var older = Entry(1, olderDay.AddHours(9));
        using var handler = new PageHandler((_, _) => Respond(Page([], null)),
            olderEntries: () => Respond(Page([older], null)),
            labels: ["Rent"]);
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transactions-show-older']")));

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(TransactionLogFilter.None with { Labels = ["Rent"] }));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-clear-filters']")));
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(["Rent"], QueryHelpers.ParseQuery(handler.Requests[1].Query)["labels"].ToArray());
        Assert.Single(handler.OlderRequests);

        cut.Find("[data-testid='transactions-clear-filters']").Click();

        cut.WaitForAssertion(() => Assert.Equal($"Show from {DateFormatter.Format(olderDay)}",
            cut.Find("[data-testid='transactions-show-older']").TextContent.Trim()));
        Assert.Empty(toolbar.Instance.Filter.Labels);
        Assert.Equal(3, handler.Requests.Count);
        Assert.False(QueryHelpers.ParseQuery(handler.Requests[2].Query).ContainsKey("labels"));
        Assert.Equal(2, handler.OlderRequests.Count);
        Assert.False(QueryHelpers.ParseQuery(handler.OlderRequests[1].Query).ContainsKey("labels"));
    }

    [Fact]
    public async Task QueryStringLabelOnEmptyDefaultRange_SkipsOlderEntriesLookup_AndClearingFiltersOffersShowOlderEntries()
    {
        var olderDay = DateTime.UtcNow.Date.AddMonths(-6);
        var older = Entry(1, olderDay.AddHours(9));
        using var handler = new PageHandler((_, _) => Respond(Page([], null)),
            olderEntries: () => Respond(Page([older], null)),
            labels: ["Rent"]);
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?label=Rent");
        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-clear-filters']")));
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
        Assert.Single(handler.Requests);
        Assert.Equal(["Rent"], QueryHelpers.ParseQuery(handler.Requests[0].Query)["labels"].ToArray());
        Assert.Empty(handler.OlderRequests);

        cut.Find("[data-testid='transactions-clear-filters']").Click();

        cut.WaitForAssertion(() => Assert.Equal($"Show from {DateFormatter.Format(olderDay)}",
            cut.Find("[data-testid='transactions-show-older']").TextContent.Trim()));
        Assert.Empty(cut.FindComponent<TransactionLogToolbar>().Instance.Filter.Labels);
        Assert.Equal(2, handler.Requests.Count);
        Assert.False(QueryHelpers.ParseQuery(handler.Requests[1].Query).ContainsKey("labels"));
        var probeQuery = QueryHelpers.ParseQuery(Assert.Single(handler.OlderRequests).Query);
        Assert.False(probeQuery.ContainsKey("labels"));
    }

    [Theory]
    [InlineData("?range=forever")]
    [InlineData("?from=yesterday")]
    public async Task EmptyRangeFromAnUnusableRangeQuery_StillOffersTheLatestOlderEntry(string query)
    {
        var olderDay = DateTime.UtcNow.Date.AddMonths(-6);
        using var handler = new PageHandler((_, _) => Respond(Page([], null)),
            olderEntries: () => Respond(Page([Entry(1, olderDay.AddHours(9))], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/Transactions{query}");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transactions-show-older']")));
        Assert.Equal("3M", cut.FindComponent<TransactionBalanceRange>().Instance.SelectedRange);
        Assert.Single(cut.FindAll("[data-testid='transactions-empty'] button"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PickingARange_HidesTheOlderEntriesAction_WithoutLookingAgain(bool custom)
    {
        var older = Entry(1, DateTime.UtcNow.AddMonths(-6));
        using var handler = new PageHandler((_, _) => Respond(Page([], null)),
            olderEntries: () => Respond(Page([older], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transactions-show-older']")));
        var range = cut.FindComponent<TransactionBalanceRange>();

        if (custom)
            await cut.InvokeAsync(() => range.Instance.CustomDateRangeChanged.InvokeAsync(new DateRange(_oct13.Date, _oct15.Date)));
        else
            await cut.InvokeAsync(() => range.Instance.SelectedRangeChanged.InvokeAsync("3M"));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-empty']")));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Single(handler.OlderRequests);
        Assert.Equal(custom ? "Custom" : "3M", range.Instance.SelectedRange);
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
    }

    [Theory]
    [InlineData("Month", "Show past 3 months", "3M")]
    [InlineData("1M", "Show past 3 months", "3M")]
    [InlineData("3M", "Show past 6 months", "6M")]
    [InlineData("6M", null, null)]
    [InlineData("YTD", null, null)]
    public async Task EmptyPickedRange_OffersTheNextLongerOne(string picked, string? label, string? longer)
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/Transactions?range={picked}");
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-empty']")));
        Assert.Equal(label, cut.FindAll("[data-testid='transactions-empty'] button").SingleOrDefault()?.TextContent.Trim());
        if (longer is null) return;

        cut.Find("[data-testid='transactions-longer-range']").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        Assert.Equal(longer, cut.FindComponent<TransactionBalanceRange>().Instance.SelectedRange);
    }

    [Fact]
    public async Task FailedOlderEntriesLookup_KeepsTheEmptyState()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)),
            olderEntries: () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Nothing recorded ", cut.Find("[data-testid='transactions-empty']").TextContent));
        Assert.Single(handler.OlderRequests);
        Assert.Equal(1, handler.ExistsRequests);
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
        Assert.Empty(cut.FindAll("[data-testid='transactions-error']"));
    }

    [Fact]
    public async Task EmptyPaintedSnapshot_DoesNotLookForOlderEntriesUntilTheFreshPageIsEmpty_AndShowsTheActionWithoutRewritingTheSnapshot()
    {
        var olderDay = DateTime.UtcNow.Date.AddMonths(-6);
        var older = Entry(1, olderDay.AddHours(9));
        var snapshots = new JsonSnapshotService();
        using (var firstHandler = new PageHandler((_, _) => Respond(Page([], null)), olderEntries: () => Respond(Page([older], null))))
        await using (var firstVisit = CreateContext(firstHandler, snapshots: snapshots))
        {
            var first = firstVisit.Render<TransactionsPage>();
            first.WaitForAssertion(() => Assert.Single(first.FindAll("[data-testid='transactions-show-older']")));
            first.WaitForAssertion(() => Assert.Equal(1, snapshots.WritesFor("transactions-first-page:v1:7")));
        }

        var refresh = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => refresh.Task, olderEntries: () => Respond(Page([older], null)));
        await using var context = CreateContext(handler, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        // The stored empty page paints immediately, but the older-entry probe must wait for the fresh response
        // and no stale "Show from" action is painted from storage.
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-empty']"));
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
        Assert.Empty(handler.OlderRequests);

        refresh.SetResult(JsonResponse(Page([], null)));

        cut.WaitForAssertion(() => Assert.Equal($"Show from {DateFormatter.Format(olderDay)}",
            cut.Find("[data-testid='transactions-show-older']").TextContent.Trim()));
        Assert.Single(handler.OlderRequests);
        Assert.Equal(0, handler.ExistsRequests);
        Assert.Single(cut.FindAll("[data-testid='transactions-empty'] button"));
        Assert.Equal(1, snapshots.WritesFor("transactions-first-page:v1:7"));
    }

    [Fact]
    public async Task EmptyPaintedSnapshot_WhoseFreshPageHasRows_NeverLooksForOlderEntries()
    {
        var snapshots = new JsonSnapshotService();
        await VisitOnce(snapshots, Page([], null));
        var refresh = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => refresh.Task,
            olderEntries: () => Respond(Page([Entry(9, DateTime.UtcNow.Date.AddMonths(-6))], null)));
        await using var context = CreateContext(handler, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-empty']"));
        Assert.Empty(handler.OlderRequests);

        refresh.SetResult(JsonResponse(Page([Entry(1, _oct15)], null)));

        cut.WaitForAssertion(() => Assert.Equal([1L], EntryIds(cut)));
        Assert.Empty(handler.OlderRequests);
    }

    [Fact]
    public async Task NonEmptyDefaultRangeLoad_AndItsRepeatVisit_NeverLookForOlderEntries()
    {
        var snapshots = new JsonSnapshotService();
        var page = Page([Entry(1, _oct15)], null);
        using (var firstHandler = new PageHandler((_, _) => Respond(page),
            olderEntries: () => Respond(Page([Entry(9, DateTime.UtcNow.Date.AddMonths(-6))], null))))
        await using (var firstVisit = CreateContext(firstHandler, snapshots: snapshots))
        {
            var first = firstVisit.Render<TransactionsPage>();
            first.WaitForAssertion(() => Assert.Equal([1L], EntryIds(first)));
            first.WaitForAssertion(() => Assert.Equal(1, snapshots.WritesFor("transactions-first-page:v1:7")));
            Assert.Empty(firstHandler.OlderRequests);
        }

        using var repeatHandler = new PageHandler((_, _) => Respond(page),
            olderEntries: () => Respond(Page([Entry(9, DateTime.UtcNow.Date.AddMonths(-6))], null)));
        await using var repeatVisit = CreateContext(repeatHandler, snapshots: snapshots);
        var repeat = repeatVisit.Render<TransactionsPage>();
        repeat.WaitForAssertion(() => Assert.Single(repeatHandler.Requests));
        Assert.Equal([1L], EntryIds(repeat));
        Assert.Empty(repeatHandler.OlderRequests);
    }

    [Fact]
    public async Task EmptyPaintedSnapshot_WhenRefreshFails_DoesNotLookForOlderEntries_AndKeepsTheEmptyStateUnderANotice()
    {
        var older = Entry(1, DateTime.UtcNow.Date.AddMonths(-6));
        var snapshots = new JsonSnapshotService();
        using (var firstHandler = new PageHandler((_, _) => Respond(Page([], null)), olderEntries: () => Respond(Page([older], null))))
        await using (var firstVisit = CreateContext(firstHandler, snapshots: snapshots))
        {
            var first = firstVisit.Render<TransactionsPage>();
            first.WaitForAssertion(() => Assert.Single(first.FindAll("[data-testid='transactions-show-older']")));
            first.WaitForAssertion(() => Assert.Equal(1, snapshots.WritesFor("transactions-first-page:v1:7")));
        }

        using var handler = new PageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
            olderEntries: () => Respond(Page([older], null)));
        await using var context = CreateContext(handler, snapshots: snapshots);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-refresh-error']")));
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-empty']"));
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
        Assert.Empty(handler.OlderRequests);
    }

    [Fact]
    public async Task ClickingShowFrom_UpdatesTheInsightsRangeAndCustomSnapshot_KeepsTheEchoGuard()
    {
        var olderDay = DateTime.UtcNow.Date.AddMonths(-6);
        var today = DateTime.UtcNow.Date;
        var older = Entry(1, olderDay.AddHours(9));
        var snapshots = new JsonSnapshotService();
        using var handler = new PageHandler(
            (count, _) => Respond(Page(count == 1 ? [] : [older], null)),
            olderEntries: () => Respond(Page([older], null)));
        await using var context = CreateContext(handler, snapshots: snapshots);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transactions-show-older']")));

        cut.WaitForAssertion(() => Assert.Single(handler.RangeChangeRequests));
        var defaultSummary = QueryHelpers.ParseQuery(handler.RangeChangeRequests[0].Query);
        Assert.Equal(QueryHelpers.ParseQuery(handler.Requests[0].Query)["start"], defaultSummary["start"]);

        cut.Find("[data-testid='transactions-show-older']").Click();

        cut.WaitForAssertion(() => Assert.Equal([1L], EntryIds(cut)));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Single(handler.OlderRequests);
        cut.WaitForAssertion(() => Assert.Equal(2, handler.RangeChangeRequests.Count));
        var widenedSummary = QueryHelpers.ParseQuery(handler.RangeChangeRequests[1].Query);
        var widenedFeed = QueryHelpers.ParseQuery(handler.Requests[1].Query);
        Assert.NotEqual(defaultSummary["start"], widenedSummary["start"]);
        Assert.Equal(widenedFeed["start"], widenedSummary["start"]);
        Assert.Equal(widenedFeed["end"], widenedSummary["end"]);

        // MudDateRangePicker echoes CustomDateRangeChanged after a programmatic update; the guard must suppress a duplicate load.
        var range = cut.FindComponent<TransactionBalanceRange>();
        await cut.InvokeAsync(() => range.Instance.CustomDateRangeChanged.InvokeAsync(new DateRange(olderDay, today)));
        Assert.Equal(2, handler.Requests.Count);

        Assert.Equal(2, handler.RangeChangeRequests.Count);
        cut.WaitForAssertion(() => Assert.Equal(2, snapshots.WritesFor("transactions-first-page:v1:7")));
        var stored = await snapshots.GetAsync<TransactionsFirstPageSnapshot>("transactions-first-page:v1:7");
        Assert.NotNull(stored);
        Assert.Equal(TransactionsSnapshotStore.BuildScope(DateRangeHelper.CustomRangeKey, olderDay, today, [], [], null), stored.Scope);

        // A later default-range visit must not paint the widened custom range's rows under the 3M scope.
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var nextHandler = new PageHandler((_, _) => pending.Task, olderEntries: () => Respond(Page([older], null)));
        await using var nextVisit = CreateContext(nextHandler, snapshots: snapshots);
        var next = nextVisit.Render<TransactionsPage>();

        Assert.Empty(next.FindAll("[data-testid='transaction-history-row']"));
        Assert.NotEmpty(next.FindAll("[data-testid='transactions-loading']"));
        Assert.Empty(nextHandler.OlderRequests);

        pending.SetResult(JsonResponse(Page([], null)));
        next.WaitForAssertion(() => Assert.Single(next.FindAll("[data-testid='transactions-show-older']")));
    }

    [Fact]
    public async Task FailedFirstPage_ShowsErrorWithRetry_ThatReloads()
    {
        using var handler = new PageHandler((count, _) => count == 1
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))
            : Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Couldn't load transactions", cut.Find("[data-testid='transactions-error']").TextContent));

        cut.Find("[data-testid='transactions-error'] button").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[data-testid='transactions-error']"));
            Assert.Single(cut.FindAll("[data-testid='transaction-history-row']"));
        });
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task TimedOutFirstPage_ShowsErrorInsteadOfLoadingForever()
    {
        using var handler = new PageHandler((_, _) => Task.FromException<HttpResponseMessage>(new TaskCanceledException("timeout")));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transactions-error']")));
        Assert.Empty(cut.FindAll("[data-testid='transactions-loading']"));
    }

    [Fact]
    public async Task FailedLoadMore_KeepsShownRows_AndRetriesTheSamePage()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        using var handler = new PageHandler((count, _) => count switch
        {
            1 => Respond(Page([Entry(5, _oct15), Entry(3, _oct14)], cursor)),
            2 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)),
            _ => Respond(Page([Entry(2, _oct14)], null)),
        });
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid='transaction-history-row']").Count));

        await ScrollToEndAsync(cut);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-load-more-error']")));
        // Scrolling must not repeat a failed request on its own.
        Assert.False(CanLoadMore(cut));
        Assert.Equal(2, cut.FindAll("[data-testid='transaction-history-row']").Count);

        cut.Find("[data-testid='transactions-load-more-retry']").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[data-testid='transaction-history-row']").Count));
        Assert.Equal(handler.Requests[1].Query, handler.Requests[2].Query);
    }

    [Fact]
    public async Task OffersTheCurrenciesOfTheUsersOwnTransactions()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)), currencies: ["PLN", "USD"]);
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(["PLN", "USD"], cut.FindComponent<TransactionLogToolbar>().Instance.Currencies));
        Assert.Equal("/api/TransactionLog/Currencies/7", Assert.Single(handler.CurrencyRequests).AbsolutePath);
        Assert.DoesNotContain(handler.Requests, request => request.AbsolutePath.Contains("Currencies"));
    }

    [Fact]
    public async Task HidesTheCurrencyFilter_WhenTheUserHasOneCurrencyOnly()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)), currencies: ["PLN"]);
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        cut.WaitForAssertion(() => Assert.Equal(["PLN"], cut.FindComponent<TransactionLogToolbar>().Instance.Currencies));
        Assert.Empty(cut.FindAll("[data-testid='transactions-currency-filter']"));
    }

    [Fact]
    public async Task ChangingTheFilter_ResetsPagingAndSendsTheFilters()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        using var handler = new PageHandler((count, _) => Respond(count switch
        {
            1 => Page([Entry(5, _oct15), Entry(3, _oct14)], cursor),
            2 => Page([Entry(2, _oct14)], cursor),
            _ => Page([Entry(9, _oct13, TransactionKind.Bond, accountId: 20)], null),
        }));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid='transaction-history-row']").Count));
        await ScrollToEndAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[data-testid='transaction-history-row']").Count));
        var firstQuery = QueryHelpers.ParseQuery(handler.Requests[0].Query);
        Assert.False(firstQuery.ContainsKey("kinds"));
        Assert.False(firstQuery.ContainsKey("currencies"));

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Bond], ["USD"])));

        cut.WaitForAssertion(() =>
        {
            var entryIds = cut.FindComponents<TransactionHistoryRow>().Select(row => row.Instance.Item.EntryId).ToList();
            Assert.Equal([9L], entryIds);
        });
        Assert.Equal(3, handler.Requests.Count);
        var filtered = QueryHelpers.ParseQuery(handler.Requests[2].Query);
        Assert.False(filtered.ContainsKey("cursorDate"));
        Assert.Equal(["Bond"], filtered["kinds"].ToArray());
        Assert.Equal(["USD"], filtered["currencies"].ToArray());
        Assert.Equal(firstQuery["start"], filtered["start"]);
    }

    [Fact]
    public async Task ClickingATypeChip_ReloadsFromTheFirstPageWithThatType()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        cut.Find("[data-testid=transactions-filter-button]").Click();
        cut.FindAll("[data-testid=transactions-type-filter] button").Single(chip => chip.TextContent.Contains("Investments")).Click();

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        Assert.Equal(["Investment"], QueryHelpers.ParseQuery(handler.Requests[1].Query)["kinds"].ToArray());
    }

    [Fact]
    public async Task LaterFilterChange_WinsOverASlowerEarlierResponse()
    {
        var firstResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count == 1
            ? firstResponse.Task
            : Respond(Page([Entry(9, _oct13, TransactionKind.Bond, accountId: 20)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Bond], [])));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        firstResponse.SetResult(JsonResponse(Page([Entry(1, _oct15), Entry(2, _oct15)], null)));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal([9L], cut.FindComponents<TransactionHistoryRow>().Select(row => row.Instance.Item.EntryId));
    }

    [Fact]
    public async Task EmptyResult_WithActiveFilters_SaysNoTransactionsMatchTheFilters()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Contains("No transactions in this range", cut.Find("[data-testid='transactions-empty']").TextContent));
        Assert.DoesNotContain("filters", cut.Find("[data-testid='transactions-empty']").TextContent);

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([], ["PLN"])));

        cut.WaitForAssertion(() => Assert.Contains("No matching transactions",
            cut.Find("[data-testid='transactions-empty']").TextContent));
    }

    // An empty list below a chart that is not empty needs a reason, and the right one.
    [Theory]
    [InlineData("?range=3M", "Any balance above is carried over from before.", false)]
    [InlineData("?range=3M&currency=PLN", "Any balance above is carried over from before.", false)]
    [InlineData("?range=3M&search=rent", "The chart still shows all transactions.", true)]
    [InlineData("?range=3M&label=Rent", "The chart still shows all transactions.", true)]
    public async Task EmptyResult_SaysWhatTheChartAboveStillShows(string query, string reason, bool chartHasNote)
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/Transactions{query}");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.EndsWith(reason, cut.Find("[data-testid='transactions-empty'] p").TextContent));
        var range = cut.FindComponent<TransactionBalanceRange>().Instance;
        Assert.Contains(DateFormatter.FormatRange(range.Start, range.End), cut.Find("[data-testid='transactions-empty'] p").TextContent);
        Assert.Equal(chartHasNote ? 1 : 0, cut.FindAll("[data-testid='balance-all-transactions']").Count);

        if (chartHasNote) return;
        await cut.InvokeAsync(() => cut.FindComponent<TransactionLogToolbar>().Instance.FilterChanged.InvokeAsync(new([TransactionKind.Bond], [])));
        cut.WaitForAssertion(() => Assert.EndsWith("Any value above is from what you already hold.", cut.Find("[data-testid='transactions-empty'] p").TextContent));
    }

    [Fact]
    public async Task FailingToLoadCurrencies_StillLoadsTheTransactions()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        Assert.Empty(cut.FindComponent<TransactionLogToolbar>().Instance.Currencies);
        Assert.Empty(cut.FindAll("[data-testid='transactions-error']"));
    }

    [Fact]
    public async Task SuccessfulAccountEdit_ReloadsFromTheFirstPage_KeepingTheFilters()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        using var handler = new PageHandler((count, _) => Respond(count == 3
            ? Page([Entry(8, _oct15)], null)
            : Page([Entry(5, _oct15), Entry(3, _oct14)], cursor)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid='transaction-history-row']").Count));
        await cut.InvokeAsync(() => cut.FindComponent<TransactionLogToolbar>().Instance.SearchTextChanged.InvokeAsync("rent"));
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));

        // What a cash or bond row publishes after a successful save or delete.
        await context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync();

        cut.WaitForAssertion(() => Assert.Equal([8L],
            cut.FindComponents<TransactionHistoryRow>().Select(row => row.Instance.Item.EntryId)));
        var reload = QueryHelpers.ParseQuery(handler.Requests[2].Query);
        Assert.False(reload.ContainsKey("cursorDate"));
        Assert.Equal("rent", reload["search"].ToString());
    }

    [Fact]
    public async Task AfterDisposal_TransactionChangesNoLongerReload()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        await context.DisposeComponentsAsync();
        await context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync();

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task InvestmentRows_GetTheirValuation_InOneRequestCoveringLinkedAndUnlinkedPurchases()
    {
        using var handler = new PageHandler((_, _) => Respond(Page(
            [Entry(3, _oct15, TransactionKind.Investment, accountId: 30), Entry(4, _oct15, TransactionKind.Investment, accountId: null)], null)));
        using var services = new PageHandler((_, uri) => Task.FromResult(uri.AbsolutePath.Contains("TransactionValuations")
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create<IReadOnlyList<InvestmentTransactionValuationDto>>(
                    [new(3, 10m, 20m, 12m, 24m, 4m, 20m, "PLN", false, true), new(4, 10m, 20m, 13m, 26m, 6m, 30m, "PLN", false, true)])
            }
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await using var context = CreateContext(handler, services);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Equal(26m,
            cut.FindComponents<InvestmentTransactionRow>().Single(row => row.Instance.Transaction.Id == 4).Instance.Valuation?.CurrentValuation));
        Assert.Equal(24m, cut.FindComponents<InvestmentTransactionRow>().Single(row => row.Instance.Transaction.Id == 3).Instance.Valuation?.CurrentValuation);
        // One user-scoped request values every visible purchase, whether or not it is linked to an account.
        var request = Assert.Single(services.Requests);
        Assert.Equal("/api/InvestmentValuation/TransactionValuations/0", request.AbsolutePath);
        Assert.Equal(["3", "4"], QueryHelpers.ParseQuery(request.Query)["transactionIds"].Order().Select(id => id!));
    }

    [Fact]
    public async Task InvestmentRows_StayOnTheirFallbacks_WhenTheValuationRequestTimesOut()
    {
        using var handler = new PageHandler((_, _) => Respond(Page(
            [Entry(3, _oct15, TransactionKind.Investment, accountId: null)], null)));
        using var services = new PageHandler((_, _) => Task.FromException<HttpResponseMessage>(new TaskCanceledException("timeout")));
        await using var context = CreateContext(handler, services);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(services.Requests));
        Assert.Null(cut.FindComponent<InvestmentTransactionRow>().Instance.Valuation);
    }

    [Fact]
    public async Task DeletingAnInvestmentRow_UsesTheOwnerRoute_PublishesOnce_AndReloadsOnce()
    {
        var clock = new ManualTimeProvider();
        using var handler = new PageHandler((count, _) => Respond(count == 1
            ? Page([Entry(3, _oct15, TransactionKind.Investment, accountId: 30)], null)
            : Page([], null)));
        using var services = new PageHandler((_, uri) => Task.FromResult(new HttpResponseMessage(
            uri.AbsolutePath.StartsWith("/api/transactions/investment/") ? HttpStatusCode.NoContent : HttpStatusCode.ServiceUnavailable)));
        await using var context = CreateContext(handler, services, clock: clock);
        var published = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => published++;
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionRow>()));

        var row = cut.FindComponent<InvestmentTransactionRow>();
        await cut.InvokeAsync(() => row.Instance.OnDelete.InvokeAsync(row.Instance.Transaction));
        clock.Advance(StatusMessagesSetup.UndoTime);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-empty']")));
        Assert.Contains(services.Requests, uri => uri.AbsolutePath == "/api/transactions/investment/3");
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(1, published);
        // Deleting the last trade of a currency or label must drop it from the filter options.
        cut.WaitForAssertion(() => Assert.Equal(2, handler.CurrencyRequests.Count));
        cut.WaitForAssertion(() => Assert.Equal(2, handler.LabelRequests.Count));
    }

    [Fact]
    public async Task DeleteIsStillSentAfterLeavingThePage_AndDoesNotReloadOrFail()
    {
        var clock = new ManualTimeProvider();
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(3, _oct15, TransactionKind.Investment, accountId: 30)], null)));
        var deleted = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var services = new PageHandler((_, uri) => uri.AbsolutePath.StartsWith("/api/transactions/investment/")
            ? deleted.Task
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await using var context = CreateContext(handler, services, clock: clock);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<InvestmentTransactionRow>()));
        var row = cut.FindComponent<InvestmentTransactionRow>();
        var transaction = row.Instance.Transaction;
        var onDelete = row.Instance.OnDelete;

        await cut.InvokeAsync(() => onDelete.InvokeAsync(transaction));
        await context.DisposeComponentsAsync();
        clock.Advance(StatusMessagesSetup.UndoTime);
        Assert.Contains(services.Requests, uri => uri.AbsolutePath.StartsWith("/api/transactions/investment/"));
        deleted.SetResult(new HttpResponseMessage(HttpStatusCode.NoContent));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task UnlinkedRowsExpandWithOwnerCommandsAndWithoutRunningValues()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([
            Entry(1, _oct15, accountId: null), Entry(2, _oct15, TransactionKind.Bond, null),
            Entry(3, _oct15, TransactionKind.Investment, null)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindComponents<TransactionHistoryRow>().Count));
        foreach (var row in cut.FindAll("[data-testid='transaction-history-row'] [role=button][tabindex='0']"))
            row.Click();
        Assert.Contains("Units change", cut.Markup);
        Assert.DoesNotContain("Running balance", cut.Markup);
        Assert.DoesNotContain("position ", cut.Markup, StringComparison.OrdinalIgnoreCase);
        var actions = cut.FindAll("button").Select(button => button.TextContent.Trim()).ToList();
        Assert.Equal(3, actions.Count(action => action == "Edit"));
        Assert.Equal(3, actions.Count(action => action == "Delete"));
        Assert.DoesNotContain("Remove", actions);
    }

    [Fact]
    public async Task DividendRows_ShowTickerHoldingAndCashReceived_AndExpandToEditAndDelete()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(4, _oct15, TransactionKind.Dividend), Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Dividend", "Cash"],
            cut.FindAll("[data-testid='transaction-history-row']").Select(row => row.GetAttribute("data-kind"))));
        var row = cut.FindComponent<DividendTransactionRow>();
        Assert.Equal(4, row.Instance.Payment.Id);
        Assert.Contains("VWRL", row.Markup);
        Assert.Contains("Vanguard FTSE All-World", row.Markup);
        Assert.Contains("+12.345 USD", row.Markup);
        // The browser handles Space and Enter on a native button, including suppressing page scroll.
        var toggle = row.Find("button[aria-expanded]");
        Assert.Equal("button", toggle.GetAttribute("type"));
        Assert.Empty(toggle.QuerySelectorAll("div, p, button, [tabindex]"));
        Assert.Contains("VWRL", toggle.GetAttribute("aria-label"));
        Assert.Equal("false", toggle.GetAttribute("aria-expanded"));

        toggle.Click();

        Assert.Equal("true", row.Find("button[aria-expanded]").GetAttribute("aria-expanded"));
        Assert.Contains("Payment date", row.Markup);
        Assert.Contains("Row 4", row.Markup);
        Assert.Equal(["Edit", "Delete"], row.FindAll("button:not([aria-expanded])").Select(button => button.TextContent.Trim()));
        row.Find("button[aria-expanded]").Click();
        Assert.Equal("false", row.Find("button[aria-expanded]").GetAttribute("aria-expanded"));
    }

    [Fact]
    public async Task EditingADividendRow_OpensTheFormOnThatPayment_AndASavePublishesOnceAndReloads()
    {
        var snapshots = new JsonSnapshotService();
        var dividend = (DividendTransactionLogItemDto)Entry(4, _oct15, TransactionKind.Dividend);
        var refresh = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count == 1 ? Respond(Page([dividend], null)) : refresh.Task);
        using var formsHandler = RecordingHttpHandler.ForEntryForms(
            holdings: [new DividendHoldingOption(42, "Vanguard FTSE All-World", "VWRL", "XLON", "USD")]);
        await using var context = CreateContext(handler, formsHandler: formsHandler, snapshots: snapshots);
        var published = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => published++;
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<DividendTransactionRow>()));
        var row = cut.FindComponent<DividendTransactionRow>();

        await cut.InvokeAsync(() => row.Instance.OnEdit.InvokeAsync(row.Instance.Payment));

        Assert.Equal(4, cut.FindComponent<DividendPaymentFormBody>().Instance.Payment!.Id);
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<MudSelect<long>>(), s => s.Instance.Label == "Holding"));
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save").Click());

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        Assert.Contains("transactions-changed-at:v1:7", snapshots.Keys);
        Assert.DoesNotContain("transactions-first-page:v1:7", snapshots.Keys);
        Assert.Empty(cut.FindComponents<DividendTransactionRow>());
        refresh.SetResult(JsonResponse(Page([dividend with { Amount = 15.50m }], null)));
        cut.WaitForAssertion(() => Assert.Equal(15.50m, cut.FindComponent<DividendTransactionRow>().Instance.Payment.Amount));
        Assert.Single(formsHandler.Requests, r => r.Method == HttpMethod.Put && r.PathAndQuery == "/api/dividends/4");
        Assert.Equal(1, published);
        Assert.Empty(cut.FindComponents<DividendPaymentForm>());
        cut.WaitForAssertion(() => Assert.Equal(2, handler.LabelRequests.Count));
    }

    [Theory]
    [InlineData(TransactionKind.Dividend, "/api/dividends/4")]
    [InlineData(TransactionKind.Investment, "/api/transactions/investment/4")]
    public async Task DeletingARow_HidesItAtOnce_AndIsSentAndReloadedWhenUndoIsOver(TransactionKind kind, string route)
    {
        var clock = new ManualTimeProvider();
        var snapshots = new JsonSnapshotService();
        // The answer still has the row, as when it was read just before the delete arrived.
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(4, _oct15, kind), Entry(5, _oct15)], null)));
        using var formsHandler = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(handler, formsHandler: formsHandler, snapshots: snapshots, clock: clock);
        var published = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => published++;
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, RowCount(cut)));

        await DeleteAsync(cut, kind);

        cut.WaitForAssertion(() => Assert.Equal(1, RowCount(cut)));
        Assert.DoesNotContain(formsHandler.Requests, r => r.Method == HttpMethod.Delete);
        Assert.Contains("transactions-first-page:v1:7", snapshots.Keys);
        Assert.Equal(0, published);

        clock.Advance(StatusMessagesSetup.UndoTime);

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        Assert.Equal(route, Assert.Single(formsHandler.Requests, r => r.Method == HttpMethod.Delete).PathAndQuery);
        Assert.Contains("transactions-changed-at:v1:7", snapshots.Keys);
        Assert.Equal(1, published);
        cut.WaitForAssertion(() => Assert.Equal(1, RowCount(cut)));
    }

    [Theory]
    [InlineData(TransactionKind.Dividend)]
    [InlineData(TransactionKind.Investment)]
    public async Task UndoingADelete_BringsTheRowBack_AndSendsNothing(TransactionKind kind)
    {
        var clock = new ManualTimeProvider();
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(4, _oct15, kind)], null)));
        using var formsHandler = RecordingHttpHandler.ForEntryForms();
        await using var context = CreateContext(handler, formsHandler: formsHandler, clock: clock);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Equal(1, RowCount(cut)));
        await DeleteAsync(cut, kind);
        cut.WaitForAssertion(() => Assert.Equal(0, RowCount(cut)));

        await cut.InvokeAsync(context.Services.GetRequiredService<StatusMessages>().PressAsync);
        clock.Advance(StatusMessagesSetup.UndoTime);

        cut.WaitForAssertion(() => Assert.Equal(1, RowCount(cut)));
        Assert.DoesNotContain(formsHandler.Requests, r => r.Method == HttpMethod.Delete);
        Assert.Single(handler.Requests);
    }

    private static int RowCount(IRenderedComponent<TransactionsPage> cut) =>
        cut.FindAll("[data-testid='transaction-history-row']").Count;

    private static Task DeleteAsync(IRenderedComponent<TransactionsPage> cut, TransactionKind kind)
    {
        if (kind == TransactionKind.Dividend)
        {
            var dividend = cut.FindComponent<DividendTransactionRow>().Instance;
            return cut.InvokeAsync(() => dividend.OnDelete.InvokeAsync(dividend.Payment));
        }

        var investment = cut.FindComponent<InvestmentTransactionRow>().Instance;
        return cut.InvokeAsync(() => investment.OnDelete.InvokeAsync(investment.Transaction));
    }

    [Fact]
    public async Task DividendsChip_FiltersTheFeedAndRangeChange_AndAddOpensOnDividend()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var header = RenderPageActions(context);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));
        cut.WaitForAssertion(() => Assert.Single(handler.RangeChangeRequests));

        cut.Find("[data-testid=transactions-filter-button]").Click();
        cut.FindAll("[data-testid=transactions-type-filter] button").Single(chip => chip.TextContent.Contains("Dividends")).Click();

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        Assert.Equal(["Dividend"], QueryHelpers.ParseQuery(handler.Requests[1].Query)["kinds"].ToArray());
        cut.WaitForAssertion(() => Assert.Equal(2, handler.RangeChangeRequests.Count));
        Assert.Equal(["Dividend"], QueryHelpers.ParseQuery(handler.RangeChangeRequests[1].Query)["kinds"].ToArray());
        header.Find("[data-testid='transactions-add']").Click();
        Assert.Equal(AddTransactionKind.Dividend, cut.FindComponent<AddTransactionDialog>().Instance.InitialKind);
    }

    [Fact]
    public async Task HeaderOffersAddAndImportExport()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);

        var header = RenderPageActions(context);
        var cut = context.Render<TransactionsPage>();

        header.WaitForAssertion(() => Assert.NotEmpty(header.FindAll("[data-testid='transactions-add']")));
        Assert.NotEmpty(header.FindAll("[data-testid='transactions-import-export']"));
    }

    [Fact]
    public async Task OffersAScrollToTopButton_After400PixelsAndDefersMotionToCss()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        var scrollToTop = cut.FindComponent<MudScrollToTop>();
        Assert.Equal(400, scrollToTop.Instance.TopOffset);
        Assert.Equal(ScrollBehavior.Auto, scrollToTop.Instance.ScrollBehavior);
        Assert.Equal("Scroll to top", cut.Find("[data-testid='transactions-scroll-to-top']").GetAttribute("aria-label"));
    }

    [Fact]
    public async Task BondBalanceReview_RunsOnDemandAndOnlyConfirmsAfterTheOwnerReviewsTheSale()
    {
        BondRedemptionCandidateDto sale = new(15, "EDO0525", 72, _oct15, 0.67m, 0.01m, 0.68m);
        using var ledger = new RecordingHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/transactions/bonds/redemption-candidates" => new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { sale }) },
            "/api/transactions/bonds/72/confirm-full-redemption" => new(HttpStatusCode.NoContent),
            _ => new(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<MaturedBondHoldingDto>()) }
        });
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler, bondLedger: ledger);
        var saved = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => saved++;
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Bonds"));
        Assert.Empty(cut.FindAll("[data-testid='review-bond-balances']"));
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Bonds").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='review-bond-balances']")));
        Assert.DoesNotContain(ledger.Requests, r => r.PathAndQuery.EndsWith("/redemption-candidates", StringComparison.Ordinal));
        cut.Find("[data-testid='review-bond-balances']").Click();
        cut.WaitForAssertion(() => Assert.Contains("EDO0525", cut.Find("[data-testid='redemption-candidate']").TextContent));
        Assert.Contains("Remaining 0.01 units", cut.Find("[data-testid='redemption-candidate']").TextContent);
        Assert.Empty(cut.FindAll("[data-testid='confirm-redemption']"));
        cut.Find("[data-testid='review-sale']").Click();
        Assert.Contains("0.68 units", cut.Find("[data-testid='redemption-candidate']").TextContent);
        cut.Find("[data-testid='cancel-redemption']").Click();
        Assert.Empty(cut.FindAll("[data-testid='confirm-redemption']"));
        Assert.All(ledger.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Equal(0, saved);

        cut.Find("[data-testid='review-sale']").Click();
        cut.Find("[data-testid='confirm-redemption']").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, saved));
        var request = Assert.Single(ledger.Requests, r => r.Method == HttpMethod.Post);
        Assert.Equal("/api/transactions/bonds/72/confirm-full-redemption", request.PathAndQuery);
        Assert.Equal(new ConfirmBondRedemptionRequest(15, _oct15, 0.67m, 0.01m, true),
            JsonSerializer.Deserialize<ConfirmBondRedemptionRequest>(request.Body, JsonSerializerOptions.Web));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='redemption-candidate']")));
    }

    [Fact]
    public async Task BondBalanceReview_StaleSaleRequiresReloadAndDoesNotPublishASave()
    {
        BondRedemptionCandidateDto sale = new(15, "EDO0525", 72, _oct15, 0.67m, -0.01m, 0.66m);
        var loads = 0;
        using var ledger = new RecordingHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/transactions/bonds/redemption-candidates" => new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(++loads == 1 ? new[] { sale } : Array.Empty<BondRedemptionCandidateDto>())
            },
            "/api/transactions/bonds/72/confirm-full-redemption" => new(HttpStatusCode.Conflict),
            _ => new(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<MaturedBondHoldingDto>()) }
        });
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler, bondLedger: ledger);
        var saved = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => saved++;
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Bonds"));
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Bonds").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='review-bond-balances']")));
        cut.Find("[data-testid='review-bond-balances']").Click();
        cut.WaitForAssertion(() => Assert.Contains("Shortfall 0.01 units", cut.Find("[data-testid='redemption-candidate']").TextContent));
        cut.Find("[data-testid='review-sale']").Click();
        Assert.Contains("0.66 units", cut.Find("[data-testid='redemption-candidate']").TextContent);
        cut.Find("[data-testid='confirm-redemption']").Click();

        cut.WaitForAssertion(() => Assert.Contains("The position has changed", cut.Markup));
        Assert.Empty(cut.FindAll("[data-testid='confirm-redemption']"));
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Reload").Click();
        cut.WaitForAssertion(() => Assert.Contains("No rounding differences to review", cut.Markup));
        Assert.Equal(2, loads);
        Assert.Equal(0, saved);
        Assert.Single(ledger.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task MaturedBond_OpensPrefilledSale_CancelLeavesLedgerAndNextAddUntouched()
    {
        BondDetails bond = new() { Id = 15, Name = "EDO0525", Type = default, Currency = DefaultCurrency.PLN };
        MaturedBondHoldingDto holding = new(bond.Id, bond.Name, 2.75m, new(2025, 5, 8));
        using var ledger = new RecordingHttpHandler(_ => new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { holding }) });
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        using var forms = RecordingHttpHandler.ForEntryForms(bonds: [bond]);
        await using var context = CreateContext(handler, formsHandler: forms, bondLedger: ledger);
        var header = RenderPageActions(context);
        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Contains("EDO0525", cut.Find("[data-testid='matured-bond']").TextContent));
        Assert.Contains("2.75 units", cut.Find("[data-testid='matured-bond']").TextContent);
        Assert.Equal("/api/transactions/bonds/matured-holdings", Assert.Single(ledger.Requests).PathAndQuery);
        await cut.InvokeAsync(() => cut.Find("[data-testid='record-redemption']").ClickAsync());

        var dialog = cut.FindComponent<AddTransactionDialog>();
        Assert.True(dialog.Instance.Visible);
        Assert.Equal(AddTransactionKind.Bond, dialog.Instance.InitialKind);
        cut.WaitForAssertion(() => Assert.Equal(bond.Id, cut.FindComponent<MudSelect<BondDetails>>().Instance.GetState(x => x.Value)?.Id));
        Assert.Equal(-holding.Units, cut.FindComponent<AddBondEntry>().Instance.ValueChange);
        Assert.Equal("true", cut.FindAll("button").Single(button => button.TextContent.Trim() == "Redeemed").GetAttribute("aria-checked"));
        Assert.Equal(holding.MaturityDate.ToDateTime(TimeOnly.MinValue), cut.FindComponent<MudDatePicker>().Instance.Date);
        await cut.InvokeAsync(() => dialog.Instance.VisibleChanged.InvokeAsync(false));
        Assert.False(dialog.Instance.Visible);
        Assert.Single(cut.FindAll("[data-testid='matured-bond']"));

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Bond], [])));
        await header.InvokeAsync(() => header.Find("[data-testid='transactions-add']").ClickAsync());
        Assert.Null(cut.FindComponent<AddBondEntry>().Instance.ValueChange);
        Assert.Null(cut.FindComponent<MudSelect<BondDetails>>().Instance.GetState(x => x.Value));
        Assert.All(ledger.Requests.Concat(forms.Requests), request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task MaturedBond_ShowsOnlyDatesTheLocalFormCanAccept()
    {
        var localNow = new DateTime(2026, 3, 9, 23, 30, 0, DateTimeKind.Local);
        MaturedBondHoldingDto[] holdings =
        [
            new(11, "Earlier", 1m, new(2026, 3, 8)),
            new(12, "Today", 1m, new(2026, 3, 9)),
            new(13, "Tomorrow", 1m, new(2026, 3, 10)),
        ];
        using var ledger = new RecordingHttpHandler(_ => new(HttpStatusCode.OK) { Content = JsonContent.Create(holdings) });
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler, bondLedger: ledger);
        context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(localNow.ToUniversalTime()));

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Earlier", "Today"],
            cut.FindAll("[data-testid='matured-bond'] strong").Select(element => element.TextContent)));
    }

    [Fact]
    public async Task BondNotices_SitBelowTheSearchBar_AndChangeTogetherWithTheRows()
    {
        var holding = new MaturedBondHoldingDto(15, "EDO0525", 1m, new(2025, 5, 8));
        using var ledger = new RecordingHttpHandler(_ => new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { holding }) });
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((count, _) => count == 1 ? Respond(Page([Entry(1, _oct15)], null)) : pending.Task);
        await using var context = CreateContext(handler, bondLedger: ledger);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".fm-tx-toolbar ~ [data-testid='matured-bond']")));

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => { _ = toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Bond], [])); });
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        // The previous rows are still on screen, so nothing appears above them yet.
        Assert.Empty(cut.FindAll("[data-testid='bond-balance-review']"));

        pending.SetResult(JsonResponse(Page([Entry(2, _oct13)], null)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".fm-tx-toolbar ~ [data-testid='bond-balance-review']")));

        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Cash], [])));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='matured-bond'], [data-testid='bond-balance-review']")));
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(TransactionLogFilter.None));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='matured-bond']")));
        Assert.Single(ledger.Requests);
    }

    [Fact]
    public async Task MaturedBond_DiscardsShortcutAfterLedgerChangeEvenIfReloadFails()
    {
        var holding = new MaturedBondHoldingDto(15, "EDO0525", 1m, new(2025, 5, 8));
        var failed = false;
        using var ledger = new RecordingHttpHandler(_ => failed
            ? new(HttpStatusCode.ServiceUnavailable)
            : new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { holding }) });
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler, bondLedger: ledger);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='record-redemption']")));

        failed = true;
        await cut.InvokeAsync(context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() => Assert.Equal(2, ledger.Requests.Count));
        Assert.Empty(cut.FindAll("[data-testid='record-redemption']"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
    }

    [Fact]
    public async Task Add_OpensTheDialogOnCash()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var header = RenderPageActions(context);
        var cut = context.Render<TransactionsPage>();
        header.WaitForAssertion(() => Assert.NotEmpty(header.FindAll("[data-testid='transactions-add']")));
        var dialog = cut.FindComponent<AddTransactionDialog>();
        Assert.False(dialog.Instance.Visible);

        header.Find("[data-testid='transactions-add']").Click();

        Assert.True(dialog.Instance.Visible);
        Assert.Equal(AddTransactionKind.Cash, dialog.Instance.InitialKind);
    }

    [Fact]
    public async Task Add_OpensOnTheSingleKindTheListIsFilteredTo()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var header = RenderPageActions(context);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Bond], [])));

        header.Find("[data-testid='transactions-add']").Click();

        Assert.Equal(AddTransactionKind.Bond, cut.FindComponent<AddTransactionDialog>().Instance.InitialKind);
    }

    [Fact]
    public async Task DialogQuery_OpensTheDialogOnTheRequestedKind_WithoutFiltering()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?dialog=add-entry&kind=bond");

        var cut = context.Render<TransactionsPage>();

        var dialog = cut.FindComponent<AddTransactionDialog>();
        Assert.True(dialog.Instance.Visible);
        Assert.Equal(AddTransactionKind.Bond, dialog.Instance.InitialKind);
        cut.WaitForAssertion(() => Assert.False(QueryHelpers.ParseQuery(handler.Requests.Last().Query).ContainsKey("kinds")));
    }

    [Fact]
    public async Task DialogQuery_OpensTheDialogOnDividend_WithoutFiltering()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?dialog=add-entry&kind=dividend");

        var cut = context.Render<TransactionsPage>();

        var dialog = cut.FindComponent<AddTransactionDialog>();
        Assert.True(dialog.Instance.Visible);
        Assert.Equal(AddTransactionKind.Dividend, dialog.Instance.InitialKind);
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<DividendPaymentFormBody>()));
        cut.WaitForAssertion(() => Assert.False(QueryHelpers.ParseQuery(handler.Requests.Last().Query).ContainsKey("kinds")));
    }

    [Fact]
    public async Task DividendSavedInTheAddDialog_PublishesChangeOnce_AndReloadsTheListOnce()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        using var formsHandler = RecordingHttpHandler.ForEntryForms(
            holdings: [new DividendHoldingOption(42, "iShares Core S&P 500", "CSPX", "XLON", "USD")]);
        await using var context = CreateContext(handler, formsHandler: formsHandler);
        var published = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => published++;
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?dialog=add-entry&kind=dividend");
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<MudSelect<long>>(), s => s.Instance.Label == "Holding"));

        var cashField = cut.FindComponents<MudNumericField<decimal?>>().Single(f => f.Instance.Label == "Cash received");
        await cut.InvokeAsync(() => cashField.Instance.ValueChanged.InvokeAsync(75m));
        await cut.InvokeAsync(() => cut.FindAll("[data-testid=add-transaction-form-dividend] button").Single(b => b.TextContent.Trim() == "Add").Click());

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Single(formsHandler.Requests, r => r.Method == HttpMethod.Post && r.PathAndQuery == "/api/dividends");
        Assert.Equal(1, published);
        Assert.Equal(2, handler.Requests.Count);
        Assert.False(cut.FindComponent<AddTransactionDialog>().Instance.Visible);
    }

    [Fact]
    public async Task InvestmentSavedInTheAddDialog_ReloadsTheList()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        await cut.InvokeAsync(() => cut.FindComponent<AddTransactionDialog>().Instance.OnSaved.InvokeAsync());

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        // A first trade in a new currency must reach the filter options too.
        cut.WaitForAssertion(() => Assert.Equal(2, handler.CurrencyRequests.Count));
    }

    [Fact]
    public async Task InvestmentSaved_PublishesTheChangeOnce_AndReloadsTheListOnce()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var published = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => published++;
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));

        await cut.InvokeAsync(() => cut.FindComponent<AddTransactionDialog>().Instance.OnSaved.InvokeAsync());
        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(1, published);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task EmptyList_ForAnOwnerWithNothingRecorded_IsAFirstRunPrompt_NotADateRangeHint()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)), ownerHasTransactions: false);
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Contains("No transactions yet", cut.Find("[data-testid='transactions-empty']").TextContent));
        var empty = cut.Find("[data-testid='transactions-empty']").TextContent;
        Assert.DoesNotContain("date range", empty);
        Assert.Equal(["/Transactions/Import/cash", "/Transactions/Import/bond", "/Transactions/Import/investment"],
            cut.FindAll("[data-testid='transactions-empty'] a").Select(link => link.GetAttribute("href")));
        Assert.Contains("Add transaction", empty);
        Assert.Empty(cut.FindAll("[data-testid='transactions-show-older']"));
    }

    [Fact]
    public async Task EmptyRange_ForAnOwnerWithData_KeepsTheDateRangeHint()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Nothing recorded ", cut.Find("[data-testid='transactions-empty']").TextContent));
        Assert.DoesNotContain("No transactions yet", cut.Markup);
    }

    [Fact]
    public async Task ClosingTheDialogOpenedByTheLink_DropsDialogAndKindFromTheUrl_KeepingOtherParameters()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/Transactions?dialog=add-entry&kind=bond&search=rent");
        var cut = context.Render<TransactionsPage>();
        var dialog = cut.FindComponent<AddTransactionDialog>();
        Assert.True(dialog.Instance.Visible);

        await cut.InvokeAsync(() => dialog.Instance.VisibleChanged.InvokeAsync(false));

        Assert.EndsWith("/Transactions?search=rent", navigation.Uri);
        Assert.True(context.Services.GetRequiredService<Bunit.TestDoubles.BunitNavigationManager>().History.First().Options.ReplaceHistoryEntry);
    }

    [Fact]
    public async Task ClosingTheDialogOpenedByTheAddButton_LeavesTheUrlAlone()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/Transactions");
        var historyBefore = context.Services.GetRequiredService<Bunit.TestDoubles.BunitNavigationManager>().History.Count;
        var header = RenderPageActions(context);
        var cut = context.Render<TransactionsPage>();
        header.WaitForAssertion(() => Assert.NotEmpty(header.FindAll("[data-testid='transactions-add']")));
        header.Find("[data-testid='transactions-add']").Click();

        await cut.InvokeAsync(() => cut.FindComponent<AddTransactionDialog>().Instance.VisibleChanged.InvokeAsync(false));

        Assert.Equal(historyBefore, context.Services.GetRequiredService<Bunit.TestDoubles.BunitNavigationManager>().History.Count);
    }

    [Fact]
    public async Task DialogQuery_WithAnUndefinedKind_OpensOnCash()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?dialog=add-entry&kind=999");

        var cut = context.Render<TransactionsPage>();

        Assert.Equal(AddTransactionKind.Cash, cut.FindComponent<AddTransactionDialog>().Instance.InitialKind);
    }

    [Fact]
    public async Task EmptyList_OffersOneWayOn_ALongerRangeOrClearFilters()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-empty']")));
        // The header already offers Import and Add, so the list only shows the way to other transactions.
        Assert.Empty(cut.FindAll("[data-testid='transactions-empty'] a"));
        Assert.Equal("Show past 6 months", Assert.Single(cut.FindAll("[data-testid='transactions-empty'] button")).TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid='transactions-clear-filters']"));

        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(new([TransactionKind.Cash], [])));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-clear-filters']")));
        Assert.Empty(cut.FindAll("[data-testid='transactions-empty'] a"));
        Assert.Single(cut.FindAll("[data-testid='transactions-empty'] button"));
        cut.Find("[data-testid='transactions-clear-filters']").Click();

        cut.WaitForAssertion(() => Assert.False(toolbar.Instance.Filter.IsActive));
        Assert.Empty(cut.FindAll("[data-testid='transactions-clear-filters']"));
    }

    [Fact]
    public async Task QueryString_Label_FiltersTheFirstPageByThoseLabels()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?label=Groceries&label=%20rent%20&label=GROCERIES&label=");

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        Assert.Equal(["Groceries", "rent"], QueryHelpers.ParseQuery(Assert.Single(handler.Requests).Query)["labels"].ToArray());
        Assert.Equal(["Groceries", "rent"], cut.FindComponent<TransactionLogToolbar>().Instance.Filter.Labels);
    }

    [Fact]
    public async Task OffersTheLabelsOfTheUsersOwnEntries_NotTheSharedCatalog()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)), labels: ["Groceries", "Rent"]);
        var forms = RecordingHttpHandler.ForEntryForms(labels: [new FinancialLabel { Id = 9, Name = "Someone else's label" }]);
        await using var context = CreateContext(handler, formsHandler: forms);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Equal(["Groceries", "Rent"], cut.FindComponent<TransactionLogToolbar>().Instance.Labels));
        Assert.Equal("/api/TransactionLog/Labels/7", Assert.Single(handler.LabelRequests).AbsolutePath);
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-label-filter']"));
        Assert.DoesNotContain(forms.Requests, request => request.PathAndQuery.Contains("FinancialLabel"));
    }

    [Fact]
    public async Task AnOlderLabelListArrivingLast_DoesNotReplaceTheNewerOne()
    {
        var first = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)), respondLabels: count => count == 1
            ? first.Task
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new List<string> { "New" }) }));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.LabelRequests));

        await cut.InvokeAsync(() => context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync());
        cut.WaitForAssertion(() => Assert.Equal(["New"], cut.FindComponent<TransactionLogToolbar>().Instance.Labels));
        first.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new List<string> { "Old" }) });
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(["New"], cut.FindComponent<TransactionLogToolbar>().Instance.Labels);
    }

    [Fact]
    public async Task QueryString_Label_IsCappedAtTheEndpointLimit()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)));
        await using var context = CreateContext(handler);
        var labels = string.Join("&", Enumerable.Range(0, TransactionLogQuery.MaxLabels + 20).Select(i => $"label=L{i}"));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?" + labels);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(handler.Requests));
        Assert.Equal(TransactionLogQuery.MaxLabels, QueryHelpers.ParseQuery(handler.Requests[0].Query)["labels"].Count);
    }

    [Fact]
    public async Task FailingToLoadLabels_StillLoadsTheTransactions_AndHidesTheLabelFilter()
    {
        using var handler = new PageHandler((_, _) => Respond(Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='transaction-history-row']")));
        Assert.Empty(cut.FindComponent<TransactionLogToolbar>().Instance.Labels);
        Assert.Empty(cut.FindAll("[data-testid='transactions-label-filter']"));
    }

    [Fact]
    public async Task PickingALabel_ReloadsFromTheFirstPage_AndClearFiltersResetsIt()
    {
        using var handler = new PageHandler((count, _) => Respond(count == 2 ? Page([], null) : Page([Entry(1, _oct15)], null)));
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests));
        var toolbar = cut.FindComponent<TransactionLogToolbar>();

        await cut.InvokeAsync(() => toolbar.Instance.FilterChanged.InvokeAsync(TransactionLogFilter.None with { Labels = ["Groceries"] }));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='transactions-clear-filters']")));
        Assert.Contains("No matching transactions", cut.Find("[data-testid='transactions-empty']").TextContent);
        Assert.Equal(["Groceries"], QueryHelpers.ParseQuery(handler.Requests[1].Query)["labels"].ToArray());
        cut.WaitForAssertion(() => Assert.Equal(2, handler.RangeChangeRequests.Count));
        Assert.Equal(["Groceries"], QueryHelpers.ParseQuery(handler.RangeChangeRequests[1].Query)["labels"].ToArray());

        cut.Find("[data-testid='transactions-clear-filters']").Click();

        cut.WaitForAssertion(() => Assert.Equal(3, handler.Requests.Count));
        Assert.False(QueryHelpers.ParseQuery(handler.Requests[2].Query).ContainsKey("labels"));
        cut.WaitForAssertion(() => Assert.Equal(3, handler.RangeChangeRequests.Count));
        Assert.False(QueryHelpers.ParseQuery(handler.RangeChangeRequests[2].Query).ContainsKey("labels"));
        Assert.Empty(toolbar.Instance.Filter.Labels);
    }

    [Fact]
    public async Task RepeatVisit_PaintsStoredPageForTheSameLabelSet_AndNeverForAnother()
    {
        var snapshots = new JsonSnapshotService();
        using (var firstHandler = new PageHandler((_, _) => Respond(Page([Entry(5, _oct15)], null)), labels: ["Groceries", "Rent"]))
        await using (var firstContext = CreateContext(firstHandler, snapshots: snapshots))
        {
            firstContext.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?label=Groceries&label=Rent");
            var firstCut = firstContext.Render<TransactionsPage>();
            firstCut.WaitForAssertion(() => Assert.Equal(1, snapshots.WritesFor("transactions-first-page:v1:7")));
        }

        // Same labels in different case and order: paints the stored page immediately alongside label-list loading.
        var samePending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var sameHandler = new PageHandler((_, _) => samePending.Task, labels: ["Groceries", "Rent"]))
        await using (var sameContext = CreateContext(sameHandler, snapshots: snapshots))
        {
            sameContext.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?label=rent&label=GROCERIES");
            var sameCut = sameContext.Render<TransactionsPage>();

            Assert.Equal([5L], EntryIds(sameCut));
            Assert.Empty(sameCut.FindAll("[data-testid='transactions-loading']"));
            sameCut.WaitForAssertion(() => Assert.Equal(["Groceries", "Rent"], sameCut.FindComponent<TransactionLogToolbar>().Instance.Labels));
            samePending.SetResult(JsonResponse(Page([Entry(6, _oct15), Entry(5, _oct15)], null)));
            sameCut.WaitForAssertion(() => Assert.Equal([6L, 5L], EntryIds(sameCut)));
        }

        // A different label selection must not paint the stored page.
        var otherPending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var otherHandler = new PageHandler((_, _) => otherPending.Task, labels: ["Groceries", "Rent"]))
        await using (var otherContext = CreateContext(otherHandler, snapshots: snapshots))
        {
            otherContext.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?label=Groceries");
            var otherCut = otherContext.Render<TransactionsPage>();

            Assert.Empty(otherCut.FindAll("[data-testid='transaction-history-row']"));
            Assert.NotEmpty(otherCut.FindAll("[data-testid='transactions-loading']"));
            otherPending.SetResult(JsonResponse(Page([Entry(9, _oct15)], null)));
            otherCut.WaitForAssertion(() => Assert.Equal([9L], EntryIds(otherCut)));
        }

        // An unfiltered visit must not paint the label-filtered snapshot either.
        var plainPending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var plainHandler = new PageHandler((_, _) => plainPending.Task, labels: ["Groceries", "Rent"]);
        await using var plainContext = CreateContext(plainHandler, snapshots: snapshots);
        var plainCut = plainContext.Render<TransactionsPage>();

        Assert.Empty(plainCut.FindAll("[data-testid='transaction-history-row']"));
        Assert.NotEmpty(plainCut.FindAll("[data-testid='transactions-loading']"));
        plainPending.SetResult(JsonResponse(Page([Entry(10, _oct15)], null)));
        plainCut.WaitForAssertion(() => Assert.Equal([10L], EntryIds(plainCut)));
    }

    [Fact]
    public async Task LoadMore_WithActiveDirectionAndLabelFilter_ForwardsBothOnTheNextPageRequest()
    {
        var cursor = new TransactionLogCursor(_oct14, TransactionKind.Cash, 3);
        using var handler = new PageHandler((count, _) => Respond(count == 1
            ? Page([Entry(5, _oct15), Entry(3, _oct14)], cursor)
            : Page([Entry(2, _oct14)], null)));
        await using var context = CreateContext(handler);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/Transactions?direction=in&label=Groceries");
        var cut = context.Render<TransactionsPage>();
        cut.WaitForAssertion(() => Assert.True(CanLoadMore(cut)));
        var toolbar = cut.FindComponent<TransactionLogToolbar>();
        Assert.Equal(TransactionFlow.In, toolbar.Instance.Filter.Direction);
        Assert.Equal(["Groceries"], toolbar.Instance.Filter.Labels);

        await ScrollToEndAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal(2, handler.Requests.Count));
        var nextQuery = QueryHelpers.ParseQuery(handler.Requests[1].Query);
        Assert.Equal("In", nextQuery["direction"].ToString());
        Assert.Equal(["Groceries"], nextQuery["labels"].ToArray());
    }

    // bUnit has no layout, so tests report the end of the list as reached the way the browser observer does.
    private static int FooterRows(IRenderedComponent<TransactionsPage> cut) =>
        cut.FindAll("[data-testid='transactions-next-rows'] .feed-entry").Count;

    private static Task ScrollToEndAsync(IRenderedComponent<TransactionsPage> cut) =>
        cut.InvokeAsync(cut.FindComponent<InfiniteScrollSentinel>().Instance.Reveal);

    private static bool CanLoadMore(IRenderedComponent<TransactionsPage> cut) => cut.HasComponent<InfiniteScrollSentinel>();

    private static TransactionLogItemDto Entry(long id, DateTime date, TransactionKind type = TransactionKind.Cash, int? accountId = 10)
    {
        var valueChange = id % 2 == 0 ? 25m : -12.5m;
        return type switch
        {
            TransactionKind.Bond => new BondTransactionLogItemDto(id, date, valueChange, $"Row {id}", 1, "PLN", null, []),
            TransactionKind.Investment => new InvestmentTransactionLogItemDto(new InvestmentTransactionDto(
                id, 7, 1, InvestmentTransactionTypeDto.Buy, 2m, 10m, "PLN", DateOnly.FromDateTime(date), null, $"Row {id}", "TCK")),
            TransactionKind.Dividend => new DividendTransactionLogItemDto(id, 42, "Vanguard FTSE All-World", "VWRL",
                DateOnly.FromDateTime(date), 12.345m, "USD", $"Row {id}"),
            _ => new CurrencyTransactionLogItemDto(id, date, valueChange, $"Row {id}", 1, "PLN", null, []),
        };
    }

    private static string NetFigures(AngleSharp.Dom.IElement net) =>
        net.QuerySelector("[data-testid='transactions-day-net-figures']")!.TextContent.Trim();

    private static TransactionLogItemsPageDto Page(IReadOnlyList<TransactionLogItemDto> items, TransactionLogCursor? cursor) =>
        new(items, cursor is null ? null : new(cursor.Date, (TransactionKindDto)cursor.Kind, cursor.EntryId));

    private static DateTime ParseDate(string value) =>
        DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static HttpResponseMessage JsonResponse(TransactionLogItemsPageDto page) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(page) };

    private static Task<HttpResponseMessage> Respond(TransactionLogItemsPageDto page) => Task.FromResult(JsonResponse(page));

    private static BunitContext CreateContext(HttpMessageHandler handler, HttpMessageHandler? services = null, RecordingHttpHandler? formsHandler = null,
        JsonSnapshotService? snapshots = null, RecordingHttpHandler? bondLedger = null, ManualTimeProvider? clock = null)
    {
        var context = new BunitContext();
        context.AddStatusMessages(clock);
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var viewport = new Mock<IBrowserViewportService>();
        viewport.Setup(service => service.SubscribeAsync(It.IsAny<Guid>(), It.IsAny<Func<BrowserViewportEventArgs, Task>>(),
                It.IsAny<ResizeOptions>(), true))
            .Returns((Guid id, Func<BrowserViewportEventArgs, Task> callback, ResizeOptions _, bool _) =>
                callback(new BrowserViewportEventArgs(id, new BrowserWindowSize(), Breakpoint.Lg, true)));
        context.Services.AddSingleton(viewport.Object);
        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession
        {
            UserId = 7,
            UserName = "guest",
            Password = string.Empty,
            UserRole = UserRole.User
        });
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(new TransactionLogHttpClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }));

        // Row enrichment (bond definitions, valuations) and the rows' own services. Enrichment requests fail,
        // which the page tolerates, so the paged-feed handler only ever sees feed requests.
        var unavailable = new HttpClient(services ?? new UnavailableHandler()) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new AssetsHttpClient(unavailable));
        context.Services.AddSingleton(new InvestmentValuationHttpClient(unavailable));
        context.Services.AddSingleton(new InstrumentSearchHttpClient(unavailable));
        context.Services.AddSingleton(new InvestmentTradesHttpClient(formsHandler?.CreateClient() ?? unavailable));
        context.Services.AddSingleton(new CashTransactionsHttpClient(unavailable));
        context.Services.AddSingleton(new BondTransactionsHttpClient(
            bondLedger?.CreateClient() ?? new HttpClient(new UnavailableHandler()) { BaseAddress = new Uri("http://localhost/") }));
        // What the add dialog's forms load when they open.
        var forms = (formsHandler ?? RecordingHttpHandler.ForEntryForms()).CreateClient();
        context.Services.AddSingleton(new CurrencyHttpClient(forms));
        context.Services.AddSingleton(new BondDetailsHttpClient(forms));
        context.Services.AddSingleton(new DividendPaymentHttpClient(forms));
        context.Services.AddSingleton(new FinanceManager.Components.Features.Labels.HttpClients.FinancialLabelHttpClient(forms));
        context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(DateTime.UtcNow));
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        // Local storage outlives the page, so a test passes the same store to two contexts to stand for a repeat visit.
        context.Services.AddSingleton<ISnapshotService>(snapshots ?? new JsonSnapshotService());
        context.Services.AddSingleton<ISnapshotRefreshCoordinator, SnapshotRefreshCoordinator>();
        context.Services.AddSingleton<TransactionsSnapshotStore>();
        context.Services.AddSingleton<ITransactionsChangedHandler>(provider => provider.GetRequiredService<TransactionsSnapshotStore>());
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        settings.Setup(service => service.GetCurrency()).Returns(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        return context;
    }

    // The layout shows the page's actions in the app bar, so a test that uses them renders that outlet too.
    private static IRenderedComponent<SectionOutlet> RenderPageActions(BunitContext context) =>
        context.Render<SectionOutlet>(parameters => parameters.Add(outlet => outlet.SectionName, "page-actions"));

    private sealed class UnavailableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    // Feed requests go to `respond`; the older-entry probe and the currency/label-options requests are answered from
    // their own fixtures (unavailable when null) and recorded apart, so request counts and indexes only ever describe the feed.
    private sealed class PageHandler(Func<int, Uri, Task<HttpResponseMessage>> respond, IReadOnlyList<string>? currencies = null,
        bool ownerHasTransactions = true, Func<Task<HttpResponseMessage>>? olderEntries = null,
        IReadOnlyList<string>? labels = null, Func<int, Task<HttpResponseMessage>>? respondLabels = null) : HttpMessageHandler
    {
        private readonly List<Uri> _requests = [];
        private readonly List<Uri> _currencyRequests = [];
        private readonly List<Uri> _rangeChangeRequests = [];
        private readonly List<Uri> _topMoversRequests = [];
        private readonly List<Uri> _daysRequests = [];
        private readonly List<Uri> _olderRequests = [];
        private readonly List<Uri> _labelRequests = [];

        public int ExistsRequests { get; private set; }

        public List<TransactionRangeChangeDto> RangeChange { get; set; } = [];
        public TransactionCashBalanceDto CashBalance { get; set; } = new([], []);

        public IReadOnlyList<Uri> RangeChangeRequests
        {
            get
            {
                lock (_requests)
                    return [.. _rangeChangeRequests];
            }
        }

        /// <summary>The days the date picker's request answers with; null fails it.</summary>
        public IReadOnlyList<DateOnly>? Days { get; set; } = [];

        public IReadOnlyList<Uri> DaysRequests
        {
            get
            {
                lock (_requests)
                    return [.. _daysRequests];
            }
        }

        public IReadOnlyList<Uri> TopMoversRequests
        {
            get
            {
                lock (_requests)
                    return [.. _topMoversRequests];
            }
        }

        public IReadOnlyList<Uri> OlderRequests
        {
            get
            {
                lock (_requests)
                    return [.. _olderRequests];
            }
        }

        public IReadOnlyList<Uri> LabelRequests
        {
            get
            {
                lock (_requests)
                    return [.. _labelRequests];
            }
        }

        public IReadOnlyList<Uri> CurrencyRequests
        {
            get
            {
                lock (_requests)
                    return [.. _currencyRequests];
            }
        }

        public IReadOnlyList<Uri> Requests
        {
            get
            {
                lock (_requests)
                    return [.. _requests];
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int count;
            lock (_requests)
            {
                if (request.RequestUri!.AbsolutePath.Contains("/Exists/", StringComparison.Ordinal))
                {
                    ExistsRequests++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(ownerHasTransactions) });
                }
                if (request.RequestUri.AbsolutePath.Contains("/CashBalance/", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(CashBalance) });
                if (request.RequestUri.AbsolutePath.Contains("/HoldingsValueByCurrency/", StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TransactionHoldingsValueDto([], [], null)) });
                if (request.RequestUri.AbsolutePath.Contains("/TopMovers/", StringComparison.Ordinal))
                {
                    _topMoversRequests.Add(request.RequestUri);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TransactionTopMoversDto("PLN", [], [], [])) });
                }
                if (request.RequestUri.AbsolutePath.Contains("/Days/", StringComparison.Ordinal))
                {
                    _daysRequests.Add(request.RequestUri);
                    return Task.FromResult(Days is null
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Days) });
                }
                if (request.RequestUri.AbsolutePath.Contains("/RangeChange/", StringComparison.Ordinal))
                {
                    _rangeChangeRequests.Add(request.RequestUri);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(RangeChange) });
                }
                if (request.RequestUri.AbsolutePath.Contains("/ItemsPage/", StringComparison.Ordinal)
                    && QueryHelpers.ParseQuery(request.RequestUri.Query)["pageSize"] == "1")
                {
                    _olderRequests.Add(request.RequestUri);
                    return olderEntries?.Invoke() ?? Respond(Page([], null));
                }
                if (request.RequestUri!.AbsolutePath.Contains("/Currencies/", StringComparison.Ordinal))
                {
                    _currencyRequests.Add(request.RequestUri);
                    return Task.FromResult(currencies is null
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(currencies) });
                }
                if (request.RequestUri!.AbsolutePath.Contains("/TransactionLog/Labels/", StringComparison.Ordinal))
                {
                    _labelRequests.Add(request.RequestUri);
                    if (respondLabels is not null)
                        return respondLabels(_labelRequests.Count);
                    return Task.FromResult(labels is null
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(labels) });
                }
                _requests.Add(request.RequestUri!);
                count = _requests.Count;
            }
            return respond(count, request.RequestUri!);
        }
    }
}