using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Components.Cards;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards;

[Trait("Category", "Unit")]
public sealed class TransactionLogCardTests
{
    private static readonly DateTime _day = new(2020, 10, 15, 9, 0, 0, DateTimeKind.Utc);

    // One row of every kind over two days, newest first; the feed continues on the last one.
    private static readonly TransactionLogItemsPageDto _page = new(
    [
        new CurrencyTransactionLogItemDto(5, _day, -12.5m, "Coffee", 1, "PLN", null, []) { BalanceAfter = 87.5m },
        new BondTransactionLogItemDto(7, _day, 2m, "", 1, "PLN", "Treasury 2030", []) { PositionAfter = 6m },
        new InvestmentTransactionLogItemDto(new InvestmentTransactionDto(6, 7, 1, InvestmentTransactionTypeDto.Buy, 2m, 50m, "USD", DateOnly.FromDateTime(_day).AddDays(-1), null, null) { Ticker = "ABC" }),
        new DividendTransactionLogItemDto(8, 1, "World Fund", "DIV", DateOnly.FromDateTime(_day).AddDays(-1), 4.5m, "USD", null),
    ], new TransactionLogCursorDto(_day.AddDays(-1), TransactionKindDto.Dividend, 8));

    [Fact]
    public async Task Header_OffersViewAllLinkToTransactionsPage()
    {
        await using var context = CreateContext(new FeedHandler(new([], null)));

        var cut = context.Render<TransactionLogCard>();

        cut.WaitForAssertion(() =>
        {
            var link = cut.Find("a[href='/Transactions']");
            Assert.Equal("View all", link.TextContent.Trim());
            Assert.Equal("View all transactions", link.GetAttribute("aria-label"));
            Assert.Contains("No transactions yet", cut.Markup);
        });
    }

    [Fact]
    public async Task AsksForTheLatestStoredRows_WhateverTheirDate_WithoutWaitingForPrices()
    {
        var handler = new FeedHandler(_page);
        await using var context = CreateContext(handler);

        var cut = context.Render<TransactionLogCard>();

        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindComponents<TransactionHistoryRow>().Count));
        var request = Assert.Single(handler.Requests, uri => uri.AbsolutePath == "/api/TransactionLog/ItemsPage/7");
        Assert.Contains("start=0001-01-01", request.Query);
        Assert.Contains("end=9999-12-31", request.Query);
        Assert.Contains("pageSize=10", request.Query);
        Assert.Contains("recoverPrices=false", request.Query);
    }

    [Fact]
    public async Task EveryKind_IsGroupedByDay_AndOnlyTheLastDayIsPartial()
    {
        await using var context = CreateContext(new FeedHandler(_page));

        var cut = context.Render<TransactionLogCard>();

        cut.WaitForAssertion(() => Assert.Equal(["Cash", "Bond", "Investment", "Dividend"],
            cut.FindAll("[data-testid='transaction-history-row']").Select(row => row.GetAttribute("data-kind"))));
        var days = cut.FindAll("[data-testid='transactions-day']");
        Assert.Equal(["Thu 15 Oct 2020 · 2", "Wed 14 Oct 2020 · 2 loaded"], days.Select(day => day.QuerySelector("header .feed-fit-narrow")!.TextContent));
        Assert.Contains("2 entries", days[0].QuerySelector("header .feed-fit-wide")!.TextContent);
        Assert.Contains("2 loaded", days[1].QuerySelector("header .feed-fit-wide")!.TextContent);
        // Nothing follows inside the card, so the header must not point below.
        Assert.DoesNotContain("more below", days[1].TextContent);
        Assert.Equal(["false", "true"], cut.FindAll("[data-testid='transactions-day-net']").Select(net => net.GetAttribute("data-partial")));
    }

    [Fact]
    public async Task AnEntryDeletedOnTheTransactionsPage_IsHiddenWhileItCanBeUndone()
    {
        await using var context = CreateContext(new FeedHandler(_page));
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var cut = context.Render<TransactionLogCard>();
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll(".feed-summary").Count));
        var entry = cut.FindComponent<TransactionHistoryRow>().Instance.Item;

        await cut.InvokeAsync(() => messages.Delete(entry.Key, "Entry", () => Task.FromResult<string?>(null)));
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".feed-summary").Count));

        await cut.InvokeAsync(messages.PressAsync);
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll(".feed-summary").Count));
    }

    [Fact]
    public async Task OpenedRows_OfferDetailsButNoEditOrDelete()
    {
        await using var context = CreateContext(new FeedHandler(_page));
        var cut = context.Render<TransactionLogCard>();
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll(".feed-summary").Count));

        for (var i = 0; i < 4; i++) cut.FindAll(".feed-summary")[i].Click();

        Assert.All(cut.FindAll(".feed-summary"), row => Assert.Equal("true", row.GetAttribute("aria-expanded")));
        Assert.Equal(4, cut.FindAll(".feed-figures--read-only").Count);
        Assert.Empty(cut.FindAll(".feed-actions, button[aria-label^='Edit'], button[aria-label^='Delete']"));
        Assert.Contains("Balance before", cut.Markup);
        Assert.Equal(4, cut.FindAll(".feed-more").Count(button => button.TextContent == "More details"));
    }

    [Fact]
    public async Task BalanceTrend_IsRequestedOnlyWhenARowIsOpened()
    {
        var handler = new FeedHandler(_page);
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionLogCard>();
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll(".feed-summary").Count));
        Assert.DoesNotContain(handler.Requests, IsTrend);

        cut.FindAll(".feed-summary")[0].Click();
        cut.WaitForAssertion(() => Assert.Single(handler.Requests, IsTrend));

        // Closing and opening again answers from the same cache the Transactions page uses.
        cut.FindAll(".feed-summary")[0].Click();
        cut.FindAll(".feed-summary")[0].Click();
        Assert.Single(handler.Requests, IsTrend);
    }

    [Fact]
    public async Task FirstLoad_ShowsTheSharedSkeletonRows()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        await using var context = CreateContext(new FeedHandler(_page) { Feed = () => pending.Task });

        var cut = context.Render<TransactionLogCard>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<TransactionListSkeleton>()));
        pending.SetResult(new(HttpStatusCode.OK) { Content = JsonContent.Create(_page) });
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindComponents<TransactionListSkeleton>());
            Assert.Equal(4, cut.FindComponents<TransactionHistoryRow>().Count);
        });
    }

    [Fact]
    public async Task RepeatVisit_PaintsTheStoredRowsWhileTheRefreshRuns()
    {
        var snapshots = new JsonSnapshotService();
        await using (var first = CreateContext(new FeedHandler(_page), snapshots))
        {
            var firstVisit = first.Render<TransactionLogCard>();
            firstVisit.WaitForAssertion(() => Assert.Equal(1, snapshots.WritesFor("transaction-log:v3:7:10")));
        }
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        await using var context = CreateContext(new FeedHandler(_page) { Feed = () => pending.Task }, snapshots);

        var cut = context.Render<TransactionLogCard>();

        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindComponents<TransactionHistoryRow>().Count));
        pending.SetResult(new(HttpStatusCode.ServiceUnavailable));
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindComponents<TransactionHistoryRow>().Count));
        Assert.DoesNotContain("Couldn't load transactions", cut.Markup);
    }

    [Theory]
    // Where the old card stored its rows, and the same content if it ever ended up under the new key.
    [InlineData("transaction-log:v2:7:10")]
    [InlineData("transaction-log:v3:7:10")]
    public async Task SnapshotInTheOldFormat_IsNotPainted_AndTheFreshRowsReplaceIt(string key)
    {
        var snapshots = new JsonSnapshotService();
        await snapshots.SetAsync(key, new OldSnapshot
        {
            UserId = 7,
            Count = 10,
            Data = [new { Kind = 0, EntryId = 1, Date = _day, ValueChange = -5m, Description = "Old row", CurrencyOrUnit = "PLN", Subtitle = "Label" }]
        });
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        await using var context = CreateContext(new FeedHandler(_page) { Feed = () => pending.Task }, snapshots);

        var cut = context.Render<TransactionLogCard>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<TransactionListSkeleton>()));
        Assert.DoesNotContain("No transactions yet", cut.Markup);
        pending.SetResult(new(HttpStatusCode.OK) { Content = JsonContent.Create(_page) });
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindComponents<TransactionHistoryRow>().Count));
        Assert.Equal(key.Contains(":v3:") ? 2 : 1, snapshots.WritesFor("transaction-log:v3:7:10"));
    }

    [Fact]
    public async Task FailedFirstLoad_OffersTryAgain_WhichLoadsTheRows()
    {
        var failed = false;
        var handler = new FeedHandler(_page)
        {
            Feed = () =>
            {
                if (failed) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(_page) });
                failed = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
        };
        await using var context = CreateContext(handler);
        var cut = context.Render<TransactionLogCard>();
        cut.WaitForAssertion(() => Assert.Contains("Couldn't load transactions", cut.Markup));

        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Try again").Click();

        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindComponents<TransactionHistoryRow>().Count));
    }

    private static bool IsTrend(Uri uri) => uri.AbsolutePath.Contains("/CashBalance/");

    private static BunitContext CreateContext(FeedHandler handler, ISnapshotService? snapshots = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        context.AddStatusMessages();
        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession
        {
            UserId = 7,
            UserName = "guest",
            Password = string.Empty,
            UserRole = UserRole.User
        });
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(new DashboardCardsSnapshotStore(new SnapshotRefreshCoordinator(
            snapshots ?? new JsonSnapshotService(), NullLogger<SnapshotRefreshCoordinator>.Instance)));
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new TransactionLogHttpClient(client));
        context.Services.AddSingleton(new BondDetailsHttpClient(client));
        context.Services.AddSingleton(new InvestmentValuationHttpClient(client));
        context.Services.AddSingleton(new CashTransactionsHttpClient(client));
        context.Services.AddSingleton(new BondTransactionsHttpClient(client));
        context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(DateTime.UtcNow));
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        return context;
    }

    private sealed class OldSnapshot : SnapshotBase
    {
        public int UserId { get; set; }
        public int Count { get; set; }
        public List<object> Data { get; set; } = [];
    }

    // Row details (bond definitions, valuations) are unavailable, which the rows tolerate.
    private sealed class FeedHandler(TransactionLogItemsPageDto page) : HttpMessageHandler
    {
        private readonly List<Uri> _requests = [];

        public Func<Task<HttpResponseMessage>> Feed { get; init; } =
            () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(page) });

        public IReadOnlyList<Uri> Requests
        {
            get { lock (_requests) return [.. _requests]; }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_requests) _requests.Add(request.RequestUri!);
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/ItemsPage/")) return Feed();
            return Task.FromResult(path.Contains("/CashBalance/")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TransactionCashBalanceDto([], [new(_day, 80)])) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}