using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Tests.Unit.Components.Features.Transactions;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Cash.Components;

[Trait("Category", "Unit")]
public class TransactionRowTests
{
    [Fact]
    public async Task CollapsedRow_DoesNotRenderDetailsUntilFirstExpanded()
    {
        await using var context = CreateContext();
        var cut = RenderRow(context, initiallyExpanded: false);

        Assert.DoesNotContain("Posting date", cut.Markup);
        Assert.DoesNotContain("Contractor details", cut.Markup);

        cut.Find("[role='button']").Click();

        Assert.Contains("Posting date", cut.Markup);
        Assert.Contains("Contractor details", cut.Markup);
        Assert.Contains("Edit", cut.Markup);

        // Collapsing keeps the rendered details so the collapse animation has content to shrink.
        cut.Find("[role='button']").Click();
        Assert.Contains("Posting date", cut.Markup);
    }

    [Fact]
    public async Task InitiallyExpandedRow_RendersDetailsImmediately()
    {
        await using var context = CreateContext();
        var cut = RenderRow(context, initiallyExpanded: true);

        Assert.Contains("Posting date", cut.Markup);
    }

    [Fact]
    public async Task ExpandedRow_KeepsDescriptionHiddenUntilMoreDetails()
    {
        await using var context = CreateContext();
        var cut = RenderRow(context, initiallyExpanded: true);

        Assert.True(cut.Find(".feed-extra").HasAttribute("hidden"));
        cut.Find(".feed-more").Click();
        Assert.Equal("true", cut.Find(".feed-more").GetAttribute("aria-expanded"));
        Assert.False(cut.Find(".feed-extra").HasAttribute("hidden"));
        Assert.Contains("Groceries", cut.Find(".feed-extra").TextContent);
    }

    [Fact]
    public async Task ExpandedRow_ShowsTheFullDescription_WhenTheTitleCutItOff()
    {
        await using var context = CreateContext();
        var description = new string('x', 100);
        var cut = RenderRow(context, initiallyExpanded: true, description);

        Assert.Contains("Description", cut.Markup);
        Assert.Contains(description, cut.Markup);
    }

    [Fact]
    public async Task Row_OffersEditAndDelete_AndDeletesThroughTheOwnerRoute()
    {
        var handler = new RecordingHttpHandler();
        var clock = new ManualTimeProvider();
        await using var context = CreateContext(handler, clock);
        var cut = context.Render<TransactionRow>(p => p
            .Add(x => x.Entry, new CashEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), -20m) { Description = "Groceries" })
            .Add(x => x.Currency, "PLN")
            .Add(x => x.InitiallyExpanded, true));
        var published = 0;
        context.Services.GetRequiredService<TransactionDataSynchronizationService>().TransactionsChanged += () => published++;

        Assert.Contains(cut.FindAll("button"), button => button.TextContent.Trim() == "Edit");
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Delete").Click();

        Assert.Equal("Groceries deleted.", context.Services.GetRequiredService<StatusMessages>().Current?.Text);
        Assert.Empty(handler.Requests);
        // The next entry can take the row's place before the delete is sent.
        cut.Render(p => p.Add(x => x.Entry, new CashEntry(8, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc), -5m) { Description = "Fuel" }));
        clock.Advance(StatusMessagesSetup.UndoTime);

        cut.WaitForAssertion(() => Assert.Equal(1, published));
        var request = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Delete, "/api/transactions/cash/7"), (request.Method, request.PathAndQuery));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Row_ShowsTheBalanceAfterTheEntry_InTheRowAndTheDetails(bool isMobile)
    {
        await using var context = CreateContext();
        var cut = context.Render<TransactionRow>(p => p
            .Add(x => x.Entry, new CashEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), -20m) { Description = "Groceries" })
            .Add(x => x.Currency, "PLN")
            .Add(x => x.BalanceAfter, 1234.5m)
            .Add(x => x.IsMobile, isMobile));

        var balance = cut.Find("[data-testid=cash-row-balance]");
        Assert.Equal(MoneyFormatter.Format(1234.5m, "PLN"), balance.TextContent.Trim());
        Assert.Equal("Balance after this entry", balance.GetAttribute("title"));

        cut.Find("[role='button']").Click();
        Assert.Contains("Running balance", cut.Markup);
        Assert.Equal(MoneyFormatter.Format(1234.5m, "PLN"), cut.Find("[data-testid=cash-row-running-balance]").TextContent.Trim());
    }

    [Fact]
    public async Task Row_WithoutABalance_RendersNoBalance()
    {
        await using var context = CreateContext();
        var cut = RenderRow(context, initiallyExpanded: true);

        Assert.Empty(cut.FindAll("[data-testid=cash-row-balance]"));
        Assert.DoesNotContain("Running balance", cut.Markup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CashTrend_RequestsOnFirstExpand_AndRetriesAFailureOnReopen(bool success)
    {
        var day = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        using var handler = new RecordingHttpHandler(_ => success
            ? new() { Content = JsonContent.Create(new TransactionCashBalanceDto([], [new(day.AddDays(-3), 100), new(day, 80)])) }
            : new(System.Net.HttpStatusCode.ServiceUnavailable));
        await using var context = CreateContext(handler);
        context.Services.AddSingleton(new TransactionLogHttpClient(handler.CreateClient()));
        context.Services.AddSingleton(NullLogger<TransactionTrendScope>.Instance);
        var cut = context.Render<TransactionTrendScope>(p => p.AddChildContent<TransactionRow>(row => row
            .Add(x => x.Entry, new CashEntry(1, day, -20)).Add(x => x.Currency, "PLN").Add(x => x.UserId, 7)));

        Assert.Empty(handler.Requests);
        cut.Find(".feed-summary").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(success ? 1 : 0, cut.FindAll(".feed-trend > svg circle").Count);
            // A failed request keeps the chart's space, so the row does not change height.
            Assert.Equal(success ? 0 : 1, cut.FindAll(".feed-trend-placeholder").Count);
            Assert.Empty(cut.FindAll(".feed-trend [role=progressbar]"));
        });
        cut.Find(".feed-summary").Click();
        cut.Find(".feed-summary").Click();
        cut.WaitForAssertion(() => Assert.Equal(success ? 1 : 2, handler.Requests.Count));
        var request = handler.Requests[0];
        Assert.StartsWith("/api/TransactionLog/CashBalance/7?", request.PathAndQuery);
        Assert.Contains("PLN", request.PathAndQuery);
    }

    [Fact]
    public async Task CashTrend_ShowsALoadingLineInTheChartSpaceUntilTheBalanceArrives()
    {
        var day = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new PendingHttpHandler(response.Task);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        await using var context = CreateContext();
        context.Services.AddSingleton(new TransactionLogHttpClient(client));
        context.Services.AddSingleton(NullLogger<TransactionTrendScope>.Instance);
        var cut = context.Render<TransactionTrendScope>(p => p.AddChildContent<TransactionRow>(row => row
            .Add(x => x.Entry, new CashEntry(1, day, -20)).Add(x => x.Currency, "PLN").Add(x => x.UserId, 7)));

        cut.Find(".feed-summary").Click();
        Assert.Single(cut.FindAll(".feed-trend-placeholder svg.feed-trend-loading[role=progressbar]"));

        response.SetResult(new() { Content = JsonContent.Create(new TransactionCashBalanceDto([], [new(day, 80)])) });
        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".feed-trend > svg circle"));
            Assert.Empty(cut.FindAll(".feed-trend-placeholder"));
        });
    }

    [Theory]
    [InlineData(-20, 80, "Share of balance", "20.0%")]
    [InlineData(-20, 0, "Share of balance", "100.0%")]
    [InlineData(-20, -1, "Balance after", "-1.00 PLN")]
    [InlineData(20, 20, "Balance after", "20.00 PLN")]
    public async Task ShareUsesPositiveOpeningBalanceOnly(int amount, int after, string title, string figure)
    {
        await using var context = CreateContext();
        var cut = context.Render<TransactionRow>(p => p
            .Add(x => x.Entry, new CashEntry(1, DateTime.UtcNow, amount)).Add(x => x.Currency, "PLN")
            .Add(x => x.BalanceAfter, after).Add(x => x.InitiallyExpanded, true));

        var metrics = cut.Find(".feed-figures").TextContent;
        Assert.Contains(title, metrics);
        Assert.Contains(figure, metrics);
    }

    [Theory]
    [InlineData(30, "+10.00 PLN", "2 entries")]
    [InlineData(-30, "-50.00 PLN", "2 payments")]
    public async Task LoadedLabelNet_RespectsCurrencyAndRefunds(int other, string net, string count)
    {
        await using var context = CreateContext();
        static CashEntry Entry(int id, int value) => new(id, DateTime.UtcNow, value) { Labels = id == 1 ? [new() { Name = "Dining" }] : [new() { Name = "Travel" }, new() { Name = "Dining" }] };
        var first = Entry(1, -20);
        var cut = context.Render<TransactionRow>(p => p
            .Add(x => x.Entry, first).Add(x => x.Currency, "PLN").Add(x => x.InitiallyExpanded, true)
            .Add(x => x.LoadedItems, [new CurrencyTransactionHistoryItem("PLN", first),
                new CurrencyTransactionHistoryItem("PLN", Entry(2, other)), new CurrencyTransactionHistoryItem("USD", Entry(3, 100))]));

        var metrics = cut.Find(".feed-figures").TextContent;
        Assert.Contains("Dining in this list", metrics);
        Assert.Contains(net, metrics);
        Assert.Contains(count, metrics);
        Assert.DoesNotContain("Balance before", metrics);
    }

    [Fact]
    public async Task ExpandedLabelTotalIncludesLaterPagesWithoutRedrawingTheSummary()
    {
        await using var context = CreateContext();
        static CurrencyTransactionHistoryItem Payment(int id) =>
            new("PLN", new CashEntry(id, DateTime.UtcNow, -20) { Labels = [new() { Name = "Dining" }] });
        List<TransactionHistoryItem> items = [Payment(1)];
        void Feed(ComponentParameterCollectionBuilder<CascadingValue<IReadOnlyList<TransactionHistoryItem>>> parameters) =>
            parameters.Add(x => x.Value, items).AddChildContent<TransactionHistoryRow>(row => row.Add(x => x.Item, items[0]));

        var cut = context.Render<CascadingValue<IReadOnlyList<TransactionHistoryItem>>>(Feed);
        cut.Find(".feed-summary").Click();
        Assert.DoesNotContain("Dining in this list", cut.Markup);
        items.Add(Payment(2));
        cut.Render(Feed);
        Assert.Contains("Dining in this list", cut.Markup);
        Assert.Contains("-40.00 PLN", cut.Find(".feed-figures").TextContent);
    }

    private static IRenderedComponent<TransactionRow> RenderRow(BunitContext context, bool initiallyExpanded, string description = "Groceries")
    {
        var entry = new CashEntry(7, new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc), -20m)
        {
            Description = description,
            ContractorDetails = "Corner shop",
        };

        return context.Render<TransactionRow>(p => p
            .Add(x => x.Entry, entry)
            .Add(x => x.Currency, "PLN")
            .Add(x => x.InitiallyExpanded, initiallyExpanded));
    }

    private static BunitContext CreateContext(RecordingHttpHandler? handler = null, ManualTimeProvider? clock = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages(clock);
        context.Services.AddSingleton(new TransactionDataSynchronizationService());
        context.Services.AddSingleton(NullLogger<TransactionRow>.Instance);
        context.Services.AddSingleton(new CashTransactionsHttpClient((handler ?? new RecordingHttpHandler()).CreateClient()));
        return context;
    }

    private sealed class PendingHttpHandler(Task<HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => response;
    }
}