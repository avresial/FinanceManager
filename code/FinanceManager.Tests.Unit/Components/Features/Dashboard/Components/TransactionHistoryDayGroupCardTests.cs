using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Transactions.Bonds.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Cash.Components.TransactionHistory;
using FinanceManager.Components.Features.Transactions.Investments.Components.TransactionHistory;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using Microsoft.AspNetCore.Components;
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
    public async Task Desktop_ShowsEveryPart_OnlyPositiveMoneyIsGreen()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, _mixedDay));

        var net = cut.Find("[data-testid='transactions-day-net']");
        Assert.Equal("-300.00 PLN · +107.18 USD · +3 units", Figures(net));
        Assert.Empty(net.QuerySelectorAll(".mud-error-text"));
        Assert.Equal("+107.18 USD", Assert.Single(net.QuerySelectorAll(".mud-success-text")).TextContent);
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
    public async Task InsideACard_BothNetFormsAreRendered_ForTheStylesheetToPickByWidth()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionHistoryDayGroupCard>(parameters => parameters
            .Add(x => x.Day, _day.Date).Add(x => x.Items, _mixedDay).Add(x => x.FitsContainer, true));

        var net = cut.Find("[data-testid='transactions-day-net']");
        // Exact text: the figures keep white space as written, so a stray line break would wrap the wide form.
        Assert.Equal(" · +3 units", net.QuerySelector(".feed-fit-wide")!.TextContent);
        Assert.Equal(" +1", net.QuerySelector(".feed-fit-narrow")!.TextContent);
        Assert.Equal("Day net: -300.00 PLN · +107.18 USD · +3 units", net.QuerySelector(".visually-hidden")!.TextContent);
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
        Assert.Contains("3 loaded · more below", cut.Find("header").TextContent);
        Assert.Empty(net.QuerySelectorAll(".mud-error-text, .mud-success-text"));
        Assert.Contains("More entries for this day may not be loaded yet", net.QuerySelector(".visually-hidden")!.TextContent);
        Assert.Equal("-300.00 PLN · +107.18 USD · +3 units so far. More entries for this day may not be loaded yet.", cut.FindComponent<MudTooltip>().Instance.Text);
    }

    [Fact]
    public async Task Phone_ShowsYearForOlderDatesAndLoadedCountForPartialDays()
    {
        await using var context = CreateContext();
        var cut = context.Render<TransactionHistoryDayGroupCard>(p => p
            .Add(x => x.Day, new DateTime(2020, 12, 19)).Add(x => x.Items, _mixedDay)
            .Add(x => x.IsMobile, true).Add(x => x.IsPartial, true));

        Assert.Contains("Sat 19 Dec 2020 · 3 loaded", cut.Find("header").TextContent);
        Assert.EndsWith("so far", Figures(cut.Find("[data-testid=transactions-day-net]")));
        Assert.Empty(cut.FindAll(".mud-card"));
    }

    [Fact]
    public async Task RepeatedParametersSkipTheDayAndCompletingItSkipsExistingRows()
    {
        await using var context = new BunitContext();
        context.Services.AddMudServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var cut = context.Render<TransactionHistoryDayGroupCard>(p => p.Add(x => x.Day, _day)
            .Add(x => x.Items, [_mixedDay[1]]).Add(x => x.IsPartial, true));
        var row = cut.FindComponent<TransactionHistoryRow>();
        var dayRenders = cut.RenderCount;
        cut.Render(p => p.Add(x => x.Items, [_mixedDay[1]]));
        Assert.Equal(dayRenders, cut.RenderCount);

        cut.Find(".feed-summary").Click();
        cut.Find(".feed-more").Click();
        var rowRenders = row.RenderCount;
        cut.Render(p => p.Add(x => x.IsPartial, false));
        Assert.True(cut.RenderCount > dayRenders);
        Assert.Equal(rowRenders, row.RenderCount);
        Assert.Equal("true", cut.Find(".feed-summary").GetAttribute("aria-expanded"));
        Assert.Equal("true", cut.Find(".feed-more").GetAttribute("aria-expanded"));
        Assert.Contains("1 entry", cut.Find("header").TextContent);
    }

    [Fact]
    public async Task ChangedInputsReachTheRowEvenWhenEnrichmentDictionariesAreReused()
    {
        await using var context = new BunitContext();
        context.Services.AddMudServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.ComponentFactories.AddStub<TransactionRow>();
        context.ComponentFactories.AddStub<BondTransactionRow>();
        context.ComponentFactories.AddStub<InvestmentTransactionRow>();
        var cash = new CurrencyTransactionHistoryItem("PLN", new CashEntry(1, _day, -300m));
        Dictionary<long, InvestmentTransactionValuationDto> valuations = [];
        Dictionary<int, BondDetails> details = [];
        var cut = context.Render<TransactionHistoryDayGroupCard>(p => p.Add(x => x.Day, _day)
            .Add(x => x.Items, [cash, _mixedDay[1], _mixedDay[2]])
            .Add(x => x.Valuations, valuations).Add(x => x.BondDetails, details));
        var rows = cut.FindComponents<TransactionHistoryRow>();
        void Check(int index, Action<ComponentParameterCollectionBuilder<TransactionHistoryDayGroupCard>> change)
        {
            var count = rows[index].RenderCount;
            cut.Render(change);
            Assert.True(rows[index].RenderCount > count);
        }

        cash.Entry.PostingDate = _day.AddMinutes(1);
        Check(0, p => p.Add(x => x.Day, _day));
        cash.Entry.ValueChange = -175;
        Check(0, p => p.Add(x => x.Day, _day));
        Assert.Contains("-175.00 PLN", cut.Find("header").TextContent);
        cash.Entry.ContractorDetails = "Store";
        Check(0, p => p.Add(x => x.Day, _day));
        cash.Entry.Description = "Edited";
        Check(0, p => p.Add(x => x.Day, _day));
        cash.Entry.Labels.Add(new() { Name = "Food" });
        Check(0, p => p.Add(x => x.Day, _day));
        cash.Entry.Labels.Single().Name = "Groceries";
        Check(0, p => p.Add(x => x.Day, _day));
        Check(0, p => p.Add(x => x.Items, [cash with { Currency = "EUR" }, _mixedDay[1], _mixedDay[2]]));
        Check(0, p => p.Add(x => x.Items, [cash with { Currency = "EUR", BalanceAfter = 23m }, _mixedDay[1], _mixedDay[2]]));
        valuations[2] = new(2, 1, 2, 3, 4, 5, 6, "USD", false, true);
        Check(1, p => p.Add(x => x.Valuations, valuations));
        details[1] = new("Bond", "Issuer", default, default, []);
        Check(2, p => p.Add(x => x.BondDetails, details));
        valuations.Clear();
        Check(1, p => p.Add(x => x.Valuations, valuations));
        details.Clear();
        Check(2, p => p.Add(x => x.BondDetails, details));
        Check(0, p => p.Add(x => x.UserId, 42));
        Check(0, p => p.Add(x => x.IsMobile, true));
        Check(0, p => p.Add(x => x.ReadOnly, true));
        Check(1, p => p.Add(x => x.OnEditInvestment, _ => { }));
        Check(1, p => p.Add(x => x.OnDeleteInvestment, _ => { }));
        Check(1, p => p.Add(x => x.OnEditDividend, _ => { }));
        Check(1, p => p.Add(x => x.OnDeleteDividend, _ => { }));
    }

    [Fact]
    public async Task HeaderReflectsDayAndLayoutChangesWithTheSameItems()
    {
        await using var context = CreateContext();
        var cut = context.Render<TransactionHistoryDayGroupCard>(p => p.Add(x => x.Day, _day).Add(x => x.Items, _mixedDay));
        cut.Render(p => p.Add(x => x.Day, _day.AddDays(-1)));
        Assert.Contains("4 Dec", cut.Find("header").TextContent);
        cut.Render(p => p.Add(x => x.CompactNet, true));
        Assert.Contains("+1", cut.Find("header").TextContent);
        cut.Render(p => p.Add(x => x.FitsContainer, true));
        Assert.NotEmpty(cut.FindAll(".feed-fit-wide"));
    }

    [Fact]
    public async Task AppendingToTheSameListUpdatesAnOpenTrendInsideAnUnchangedDay()
    {
        await using var context = new BunitContext();
        context.Services.AddMudServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        static InvestmentTransactionHistoryItem Trade(int id) =>
            new(new(id, 1, 1, InvestmentTransactionTypeDto.Buy, 2, id, "USD", new(2026, 1, id), 1, "note", "ETF"));
        List<TransactionHistoryItem> items = [Trade(3), Trade(2)];
        var cut = context.Render<CascadingValue<IReadOnlyList<TransactionHistoryItem>>>(p => p
            .Add(x => x.Value, items)
            .AddChildContent<TransactionHistoryDayGroupCard>(day => day.Add(x => x.Day, items[0].Date).Add(x => x.Items, [items[0]])));
        cut.Find(".feed-summary").Click();
        Assert.Empty(cut.FindAll(".feed-trend"));
        items.Add(Trade(1));
        cut.Render(p => p.Add(x => x.Value, items)
            .AddChildContent<TransactionHistoryDayGroupCard>(day => day.Add(x => x.Day, items[0].Date).Add(x => x.Items, [items[0]])));
        Assert.Equal("true", cut.Find(".feed-summary").GetAttribute("aria-expanded"));
        Assert.Single(cut.FindAll(".feed-trend circle"));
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