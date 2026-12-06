using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components;

[Trait("Category", "Unit")]
public sealed class TransactionHistoryDayGroupCardTests
{
    private static readonly DateTime _day = new(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);

    private static readonly IReadOnlyList<TransactionHistoryItem> _mixedDay =
    [
        new CurrencyTransactionHistoryItem("PLN", new CashEntry(1, _day, -300m)),
        new InvestmentTransactionHistoryItem(new InvestmentTransactionDto(2, 7, 1, InvestmentTransactionTypeDto.Sell, 0.25m, 428.72m, "USD", DateOnly.FromDateTime(_day), null, null)),
        new BondTransactionHistoryItem(new BondEntry(3, _day, 3m, 1)),
    ];

    [Fact]
    public async Task Desktop_ShowsEveryPart_ColouredBySign()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, _mixedDay));

        var net = cut.Find("[data-testid='transactions-day-net']");
        Assert.Equal("-300.00 PLN · +107.18 USD · +3 units", Figures(net));
        Assert.Single(net.QuerySelectorAll(".mud-error-text"));
        Assert.Equal(2, net.QuerySelectorAll(".mud-success-text").Length);
        Assert.Contains("3 entries", cut.Find(".mud-card-header").TextContent);
    }

    [Fact]
    public async Task Phone_ShowsTwoPartsAndACount_KeepingTheFullNetInTheTooltipAndForScreenReaders()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, _mixedDay).Add(x => x.IsMobile, true).Add(x => x.CompactNet, true));

        var net = cut.Find("[data-testid='transactions-day-net']");
        Assert.Equal("-300.00 PLN · +107.18 USD +1", Figures(net));
        Assert.Equal("Day net: -300.00 PLN · +107.18 USD · +3 units", net.QuerySelector(".visually-hidden")!.TextContent);
        Assert.Equal("-300.00 PLN · +107.18 USD · +3 units", cut.FindComponent<MudTooltip>().Instance.Text);
    }

    [Fact]
    public async Task LaptopWidthMobileLayout_KeepsEveryPart()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, _mixedDay).Add(x => x.IsMobile, true));

        Assert.Equal("-300.00 PLN · +107.18 USD · +3 units", Figures(cut.Find("[data-testid='transactions-day-net']")));
    }

    [Fact]
    public async Task Tooltip_AlwaysCarriesTheFullNet_AndOpensOnHoverOrFocusForTouch()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, [_mixedDay[0]]));

        var tooltip = cut.FindComponent<MudTooltip>().Instance;
        Assert.Equal("-300.00 PLN", tooltip.Text);
        Assert.True(tooltip.ShowOnHover);
        Assert.True(tooltip.ShowOnFocus);
        Assert.False(tooltip.ShowOnClick);
        // Focusable, so a tap opens the tooltip and a tap elsewhere closes it again.
        Assert.Equal("0", cut.Find("[data-testid='transactions-day-net']").GetAttribute("tabindex"));
    }

    [Fact]
    public async Task PartialDay_IsMutedAndMarkedSoFar()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, _mixedDay).Add(x => x.IsPartial, true));

        var net = cut.Find("[data-testid='transactions-day-net']");
        Assert.Equal("true", net.GetAttribute("data-partial"));
        Assert.EndsWith("so far", Figures(net));
        Assert.Empty(net.QuerySelectorAll(".mud-error-text, .mud-success-text"));
        Assert.Contains("More entries for this day may not be loaded yet", net.QuerySelector(".visually-hidden")!.TextContent);
        Assert.Equal("-300.00 PLN · +107.18 USD · +3 units so far. More entries for this day may not be loaded yet.", cut.FindComponent<MudTooltip>().Instance.Text);
    }

    [Fact]
    public async Task Desktop_DayWithCashBalances_ShowsBalanceCaptionAfterTheNet()
    {
        await using var context = CreateContext();
        IReadOnlyList<TransactionHistoryItem> items = [new CurrencyTransactionHistoryItem("PLN", new CashEntry(1, _day, -300m), 1200m), .. _mixedDay.Skip(1)];

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, items));

        var caption = cut.Find("[data-testid='transactions-day-balance-caption']");
        Assert.Equal("Balance", caption.TextContent.Trim());
        Assert.Contains("min-width: 110px", caption.GetAttribute("style"));
        // The caption is the header's last column, so the net keeps its place over the amounts.
        Assert.Equal(caption, cut.Find(".mud-card-header .w-100").LastElementChild);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BalanceCaption_IsHiddenOnTheMobileLayout_OrWithoutCashBalances(bool isMobile)
    {
        await using var context = CreateContext();
        IReadOnlyList<TransactionHistoryItem> items = isMobile
            ? [new CurrencyTransactionHistoryItem("PLN", new CashEntry(1, _day, -300m), 1200m)]
            : _mixedDay;

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, items).Add(x => x.IsMobile, isMobile));

        Assert.Empty(cut.FindAll("[data-testid='transactions-day-balance-caption']"));
    }

    private static string Figures(AngleSharp.Dom.IElement net) =>
        net.QuerySelector("[data-testid='transactions-day-net-figures']")!.TextContent.Trim();

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        // The rows have their own tests; only the header is under test here.
        context.ComponentFactories.AddStub<TransactionHistoryRow>();
        return context;
    }
}