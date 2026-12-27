using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using System.Globalization;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components;

[Trait("Category", "Unit")]
public sealed class TransactionLogToolbarTests
{
    private static readonly string[] _currencies = ["EUR", "PLN", "USD"];

    [Fact]
    public async Task Renders_CashBondsInvestmentsAndDividendsChips_NoneSelected()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, TransactionLogFilter.None, _ => { });

        var chips = cut.FindAll("[data-testid=transactions-type-filter] button");
        Assert.Equal(["Cash", "Bonds", "Investments", "Dividends"], chips.Select(chip => chip.TextContent.Trim()));
        Assert.All(chips, chip => Assert.Equal("false", chip.GetAttribute("aria-pressed")));
    }

    [Fact]
    public async Task SelectedTypes_AreMarkedSelected()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, new([TransactionKind.Bond], []), _ => { });

        var selected = cut.FindAll("[data-testid=transactions-type-filter] button[aria-pressed=true]").Select(chip => chip.TextContent.Trim());
        Assert.Equal(["Bonds"], selected);
    }

    [Fact]
    public async Task ClickingAChip_RaisesFilterChangedWithThatType()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, TransactionLogFilter.None, filter => raised = filter);

        cut.FindAll("[data-testid=transactions-type-filter] button")[2].Click();

        Assert.NotNull(raised);
        Assert.Equal([TransactionKind.Investment], raised.Kinds);
        Assert.Empty(raised.Currencies);
    }

    [Fact]
    public async Task ClickingAnotherChip_AddsItToTheSelection()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, new([TransactionKind.Cash], []), filter => raised = filter);

        cut.FindAll("[data-testid=transactions-type-filter] button")[1].Click();

        Assert.NotNull(raised);
        Assert.Equal([TransactionKind.Cash, TransactionKind.Bond], raised.Kinds);
    }

    [Fact]
    public async Task DeselectingAType_KeepsSelectedCurrencies()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, new([TransactionKind.Cash, TransactionKind.Bond], ["EUR", "USD"]), filter => raised = filter);

        cut.FindAll("[data-testid=transactions-type-filter] button")[1].Click();

        Assert.NotNull(raised);
        Assert.Equal([TransactionKind.Cash], raised.Kinds);
        Assert.Equal(["EUR", "USD"], raised.Currencies);
    }

    [Fact]
    public async Task DeselectingTheLastType_KeepsSelectedAccounts_BecauseEveryAccountIsOfferedAgain()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, new([TransactionKind.Bond], ["USD"]), filter => raised = filter);

        cut.FindAll("[data-testid=transactions-type-filter] button")[1].Click();

        Assert.NotNull(raised);
        Assert.Empty(raised.Kinds);
        Assert.Equal(["USD"], raised.Currencies);
    }

    [Fact]
    public async Task DirectionToggle_OffersAllInOut_WithAllSelectedByDefault()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, TransactionLogFilter.None, _ => { });

        var items = cut.FindAll("[data-testid='transactions-direction-filter'] button");
        Assert.Equal(["All", "In", "Out"], items.Select(item => item.TextContent.Trim()));
        Assert.Equal(["All"], SelectedDirections(cut));
    }

    [Fact]
    public async Task DirectionToggle_MarksTheFilteredDirection()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, new([], [], TransactionFlow.Out), _ => { });

        Assert.Equal(["Out"], SelectedDirections(cut));
    }

    [Theory]
    [InlineData(TransactionFlow.In, "In: money in, bond units added, investment sales, dividends")]
    [InlineData(TransactionFlow.Out, "Out: money out, bond units removed, investment purchases")]
    public async Task PickedDirection_SpellsOutItsMeaningWithoutHover(TransactionFlow direction, string expected)
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, new([], [], direction), _ => { });

        Assert.Equal(expected, cut.Find("[data-testid='transactions-direction-hint']").TextContent.Trim());
    }

    [Fact]
    public async Task AllDirections_ShowNoDirectionHint()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, TransactionLogFilter.None, _ => { });

        Assert.Empty(cut.FindAll("[data-testid='transactions-direction-hint']"));
    }

    [Fact]
    public async Task PickingADirection_RaisesFilterChangedWithIt_AndKeepsKindsCurrenciesAndLabels()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, new TransactionLogFilter([TransactionKind.Cash], ["PLN"]) { Labels = ["Rent"] },
            filter => raised = filter, labels: ["Rent"]);

        cut.FindAll("[data-testid='transactions-direction-filter'] button").Single(item => item.TextContent.Trim() == "Out").Click();

        Assert.NotNull(raised);
        Assert.Equal(TransactionFlow.Out, raised.Direction);
        Assert.Equal([TransactionKind.Cash], raised.Kinds);
        Assert.Equal(["PLN"], raised.Currencies);
        Assert.Equal(["Rent"], raised.Labels);
    }

    [Fact]
    public async Task PickingAll_ClearsTheDirection()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, new([], [], TransactionFlow.In), filter => raised = filter);

        cut.FindAll("[data-testid='transactions-direction-filter'] button").Single(item => item.TextContent.Trim() == "All").Click();

        Assert.NotNull(raised);
        Assert.Null(raised.Direction);
        Assert.False(raised.IsActive);
    }

    [Fact]
    public async Task CurrencyChips_OffersAllCurrencies_WhenNoKindIsSelected()
    {
        await using var context = CreateContext();
        var cut = RenderToolbar(context, TransactionLogFilter.None, _ => { });


        Assert.Equal(_currencies, CurrencyOptionTexts(cut));
    }

    [Fact]
    public async Task CurrencyChips_OffersCurrenciesRegardlessOfKind()
    {
        await using var context = CreateContext();
        var cut = RenderToolbar(context, new([TransactionKind.Cash, TransactionKind.Bond], []), _ => { });


        Assert.Equal(_currencies, CurrencyOptionTexts(cut));
    }

    [Fact]
    public async Task PickingACurrency_RaisesFilterChangedWithIt_AndKeepsTheKinds()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, new([TransactionKind.Cash], []), filter => raised = filter);

        cut.FindAll("[data-testid=transactions-currency-filter] button").Single(item => item.TextContent.Trim() == "PLN").Click();

        Assert.NotNull(raised);
        Assert.Equal([TransactionKind.Cash], raised.Kinds);
        Assert.Equal(["PLN"], raised.Currencies);
    }

    [Fact]
    public async Task CurrencyChips_ShowsTheSelectedCurrency()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, new([], ["USD"]), _ => { });

        Assert.Equal("USD", cut.Find("[data-testid=transactions-currency-filter] button[aria-pressed=true]").TextContent.Trim());
    }

    [Fact]
    public async Task CurrencyChips_IsHidden_WhenTheUserHasOneCurrencyOrNone()
    {
        await using var noneContext = CreateContext();
        await using var oneContext = CreateContext();

        var none = RenderToolbar(noneContext, TransactionLogFilter.None, _ => { }, currencies: []);
        var one = RenderToolbar(oneContext, TransactionLogFilter.None, _ => { }, currencies: ["PLN"]);

        Assert.Empty(none.FindAll("[data-testid='transactions-currency-filter']"));
        Assert.Empty(one.FindAll("[data-testid='transactions-currency-filter']"));
    }

    [Fact]
    public async Task CurrencyChips_StaysVisible_WhileACurrencyIsSelected()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, new([], ["PLN"]), _ => { }, currencies: ["PLN"]);

        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-currency-filter']"));
    }

    [Fact]
    public async Task SearchIsAlwaysVisibleDebouncedAndClearable()
    {
        await using var context = CreateContext();
        string? search = null;
        var cut = context.Render<TransactionLogToolbar>(p => p
            .Add(x => x.SearchText, "existing")
            .Add(x => x.SearchTextChanged, value => search = value));

        Assert.Equal("existing", cut.Find("input[aria-label='Search transactions']").GetAttribute("value"));
        var field = cut.FindComponent<MudTextField<string>>();
        Assert.Equal(400, field.Instance.DebounceInterval);
        Assert.True(field.Instance.Clearable);
        await cut.InvokeAsync(() => field.Instance.ValueChanged.InvokeAsync("mixed"));
        Assert.Equal("mixed", search);
        await cut.InvokeAsync(() => field.Instance.ValueChanged.InvokeAsync(null));
        Assert.Null(search);
    }

    [Fact]
    public async Task FilterButton_OpensThePanelWithTheKnownMatchCount_AndEscapeClosesIt()
    {
        await using var context = CreateContext();
        var cut = context.Render<TransactionLogToolbar>(p => p.Add(x => x.MatchCount, 1));
        var button = cut.Find("[data-testid=transactions-filter-button]");
        Assert.Equal("false", button.GetAttribute("aria-expanded"));

        button.Click();

        Assert.Equal("true", button.GetAttribute("aria-expanded"));
        Assert.Equal(cut.Find("dialog").Id, button.GetAttribute("aria-controls"));
        Assert.Equal("1 entry matches", cut.Find("dialog [role=status]").TextContent.Trim());

        var panel = cut.FindComponent<TransactionFilterPanel>();
        await cut.InvokeAsync(panel.Instance.CloseFromBrowserAsync);
        Assert.Equal("false", button.GetAttribute("aria-expanded"));
    }

    [Fact]
    public async Task LabelFilter_IsHidden_WhenThereAreNoLabels()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, TransactionLogFilter.None, _ => { });

        Assert.Empty(cut.FindAll("[data-testid='transactions-label-filter']"));
    }

    [Fact]
    public async Task LabelMenu_ListsTheLabelsSortedAndDistinctIgnoringCase_WithClearAllAndDone()
    {
        await using var context = CreateContext();
        var cut = RenderToolbar(context, TransactionLogFilter.None, _ => { }, labels: ["rent", "Groceries", "groceries", " Fuel "]);
        var button = cut.Find("[data-testid=transactions-filter-button]");
        Assert.Equal("Filters, 0 active", button.GetAttribute("aria-label"));
        Assert.Equal("Labels · Any", cut.Find("[data-testid=transactions-label-filter] legend").TextContent.Trim());
        Assert.Equal(["Fuel", "Groceries", "rent"], LabelOptionTexts(cut));
        Assert.True(cut.Find("[data-testid='transactions-label-clear']").HasAttribute("disabled"));
        Assert.NotEmpty(cut.FindAll("[data-testid='transactions-label-done']"));
        Assert.False(cut.FindComponent<MudBadge>().Instance.Visible);
    }

    [Fact]
    public async Task CheckingALabel_AddsItToTheFilter_KeepingTheOtherFilters_AndTheMenuOpen()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, new TransactionLogFilter([TransactionKind.Cash], ["PLN"], TransactionFlow.In) { Labels = ["Rent"] },
            filter => raised = filter, labels: ["Groceries", "Rent"]);


        cut.FindAll("[data-testid='transactions-label-option']").Single(item => item.TextContent.Contains("Groceries")).Click();

        Assert.NotNull(raised);
        Assert.Equal(["Rent", "Groceries"], raised.Labels);
        Assert.Equal([TransactionKind.Cash], raised.Kinds);
        Assert.Equal(["PLN"], raised.Currencies);
        Assert.Equal(TransactionFlow.In, raised.Direction);
        Assert.Equal("true", cut.Find("[data-testid=transactions-filter-button]").GetAttribute("aria-expanded"));
    }

    [Fact]
    public async Task UncheckingALabel_RemovesItIgnoringCase()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, TransactionLogFilter.None with { Labels = ["groceries", "Rent"] },
            filter => raised = filter, labels: ["Groceries", "Rent"]);


        var groceries = cut.FindAll("[data-testid='transactions-label-option']").Single(item => item.TextContent.Contains("Groceries"));
        groceries.Click();

        Assert.NotNull(raised);
        Assert.Equal(["Rent"], raised.Labels);
    }

    [Theory]
    [InlineData(new[] { "Groceries" }, "Filters, 1 active", "1")]
    [InlineData(new[] { "Groceries", "Rent" }, "Filters, 2 active", "2")]
    public async Task SelectedLabels_ShowInTheBadgeAndTheButtonText(string[] selected, string text, string badge)
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, TransactionLogFilter.None with { Labels = selected }, _ => { }, labels: ["Groceries", "Rent"]);

        var button = cut.Find("[data-testid=transactions-filter-button]");
        Assert.Equal(text, button.GetAttribute("aria-label"));
        Assert.Equal("Filters", button.GetAttribute("title"));
        var badgeComponent = cut.FindComponent<MudBadge>();
        Assert.True(badgeComponent.Instance.Visible);
        Assert.Equal(badge, cut.Find(".mud-badge").TextContent.Trim());
    }

    [Fact]
    public async Task LabelSearch_FiltersTheOptionsWithoutChangingTheFeedFilter()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, TransactionLogFilter.None, filter => raised = filter, labels: ["Groceries", "Rent"]);

        cut.Find("input[aria-label='Find a label']").Input("roc");

        Assert.Equal(["Groceries"], LabelOptionTexts(cut));
        Assert.Null(raised);
        cut.Find("input[aria-label='Find a label']").Input("nothing");
        Assert.Contains("No label matches.", cut.Markup);
    }

    [Fact]
    public async Task AtTheLabelLimit_OnlyUnselectedLabelsAreDisabled_AndTheLimitIsExplained()
    {
        await using var context = CreateContext();
        TransactionLogFilter? raised = null;
        string[] selected = [.. Enumerable.Range(0, TransactionLogQuery.MaxLabels).Select(i => $"L{i:000}")];
        var cut = RenderToolbar(context, TransactionLogFilter.None with { Labels = selected }, filter => raised = filter,
            labels: [.. selected, "Zz extra"]);


        Assert.Contains("Up to 100 labels", cut.Find("[data-testid='transactions-label-limit']").TextContent);
        var extra = cut.FindAll("[data-testid='transactions-label-option']").Single(item => item.TextContent.Contains("Zz extra"));
        Assert.True(extra.HasAttribute("disabled"));
        extra.Click();
        Assert.Null(raised);

        cut.FindAll("[data-testid='transactions-label-option']").Single(item => item.TextContent.Trim() == "L000").Click();
        Assert.NotNull(raised);
        Assert.Equal(TransactionLogQuery.MaxLabels - 1, raised.Labels.Count);
    }

    [Fact]
    public async Task BelowTheLabelLimit_NoOptionIsDisabled()
    {
        await using var context = CreateContext();
        var cut = RenderToolbar(context, TransactionLogFilter.None with { Labels = ["Rent"] }, _ => { }, labels: ["Groceries", "Rent"]);



        Assert.Empty(cut.FindAll("[data-testid='transactions-label-limit']"));
        Assert.All(cut.FindAll("[data-testid='transactions-label-option']"), item => Assert.False(item.HasAttribute("disabled")));
    }

    [Fact]
    public async Task LabelOptions_SortByTheCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
        try
        {
            await using var context = CreateContext();
            var cut = RenderToolbar(context, TransactionLogFilter.None, _ => { }, labels: ["Zakupy", "Śniadanie", "Rachunki", "Tankowanie"]);



            Assert.Equal(["Rachunki", "Śniadanie", "Tankowanie", "Zakupy"], LabelOptionTexts(cut));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task ALabelSelectedFromTheUrl_IsListed_EvenWhenNoEntryCarriesIt()
    {
        await using var context = CreateContext();

        var cut = RenderToolbar(context, TransactionLogFilter.None with { Labels = ["Holiday"] }, _ => { });


        Assert.Equal(["Holiday"], LabelOptionTexts(cut));
    }

    [Fact]
    public async Task ClearAll_ResetsAllFilters_AndDoneClosesThePanel()
    {
        await using var context = CreateContext();
        var module = context.JSInterop.SetupModule();
        var close = module.SetupVoid("close", _ => true);
        close.SetVoidResult();
        TransactionLogFilter? raised = null;
        var cut = RenderToolbar(context, new TransactionLogFilter([TransactionKind.Bond], [], TransactionFlow.Out) { Labels = ["Rent"] },
            filter => raised = filter, labels: ["Groceries", "Rent"]);


        cut.Find("[data-testid='transactions-label-clear']").Click();

        Assert.NotNull(raised);
        Assert.Empty(raised.Labels);
        Assert.Equal(TransactionLogFilter.None, raised);

        cut.Find("[data-testid='transactions-label-done']").Click();
        Assert.Equal("false", cut.Find("[data-testid=transactions-filter-button]").GetAttribute("aria-expanded"));
        Assert.Equal(cut.Find("dialog").Id, Assert.Single(Assert.Single(close.Invocations).Arguments));
    }

    [Fact]
    public async Task SearchPlaceholder_MentionsLabels()
    {
        await using var context = CreateContext();

        var cut = context.Render<TransactionLogToolbar>();

        Assert.Contains("labels", cut.FindComponents<MudTextField<string>>().Single().Instance.Placeholder);
    }

    [Fact]
    public async Task Search_SearchesOnce_WhenKeysFollowEachOtherQuickly()
    {
        await using var context = CreateContext();
        var (cut, clock, searches) = RenderSearch(context);

        foreach (var text in new[] { "r", "re", "ren", "rent" })
        {
            await TypeAsync(cut, text);
            await cut.InvokeAsync(() => clock.Advance(350));
        }

        Assert.Empty(searches);
        await cut.InvokeAsync(() => clock.Advance(50));
        cut.WaitForAssertion(() => Assert.Equal(["rent"], searches));
    }

    [Fact]
    public async Task Search_SearchesAtOnceAndOnlyOnce_WhenEnterIsPressed()
    {
        await using var context = CreateContext();
        var (cut, clock, searches) = RenderSearch(context);
        await TypeAsync(cut, "rent");

        await PressEnterAsync(cut);
        Assert.Equal(["rent"], searches);

        await cut.InvokeAsync(() => clock.Advance(1000));
        await PressEnterAsync(cut);
        Assert.Equal(["rent"], searches);
    }

    [Fact]
    public async Task Search_SearchesAtOnceAndOnlyOnce_WhenTheFieldIsLeft()
    {
        await using var context = CreateContext();
        var (cut, clock, searches) = RenderSearch(context);
        await TypeAsync(cut, "rent");

        await cut.Find(_searchInput).BlurAsync(new());
        Assert.Equal(["rent"], searches);

        await cut.InvokeAsync(() => clock.Advance(1000));
        Assert.Equal(["rent"], searches);
    }

    [Fact]
    public async Task Search_ClearsAtOnceAndOnlyOnce_WhenTheClearButtonIsPressed()
    {
        await using var context = CreateContext();
        var (cut, clock, searches) = RenderSearch(context);
        await TypeAsync(cut, "rent");
        await cut.InvokeAsync(() => clock.Advance(400));
        cut.WaitForAssertion(() => Assert.Equal(["rent"], searches));

        await cut.Find(".mud-input-clear-button").ClickAsync(new());
        Assert.Equal(2, searches.Count);
        Assert.True(string.IsNullOrEmpty(searches[1]));

        await cut.InvokeAsync(() => clock.Advance(1000));
        Assert.Equal(2, searches.Count);
    }

    private const string _searchInput = "input[aria-label='Search transactions']";

    private static (IRenderedComponent<TransactionLogToolbar> Cut, ManualTimeProvider Clock, List<string?> Searches) RenderSearch(BunitContext context)
    {
        var clock = new ManualTimeProvider();
        context.Services.AddSingleton<TimeProvider>(clock);
        List<string?> searches = [];
        var cut = context.Render<TransactionLogToolbar>(p => p.Add(x => x.SearchTextChanged, searches.Add));
        return (cut, clock, searches);
    }

    private static Task TypeAsync(IRenderedComponent<TransactionLogToolbar> cut, string text) =>
        cut.Find(_searchInput).InputAsync(new ChangeEventArgs { Value = text });

    private static Task PressEnterAsync(IRenderedComponent<TransactionLogToolbar> cut) =>
        cut.Find(_searchInput).KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

    private static string[] LabelOptionTexts(IRenderedComponent<IComponent> cut) =>
        [.. cut.FindAll("[data-testid='transactions-label-option']").Select(item => item.TextContent.Trim())];

    private static string[] SelectedDirections(IRenderedComponent<IComponent> cut) =>
        [.. cut.FindAll("[data-testid='transactions-direction-filter'] button[aria-pressed=true]").Select(item => item.TextContent.Trim())];

    private static string[] CurrencyOptionTexts(IRenderedComponent<IComponent> cut) =>
        [.. cut.FindAll("[data-testid=transactions-currency-filter] button").Select(item => item.TextContent.Trim())];

    private static IRenderedComponent<TransactionLogToolbar> RenderToolbar(
        BunitContext context,
        TransactionLogFilter filter,
        Action<TransactionLogFilter> onChanged,
        IReadOnlyList<string>? currencies = null,
        IReadOnlyList<string>? labels = null)
    {
        var cut = context.Render<TransactionLogToolbar>(p => p
            .Add(x => x.Currencies, currencies ?? _currencies)
            .Add(x => x.Filter, filter)
            .Add(x => x.FilterChanged, onChanged)
            .Add(x => x.Labels, labels ?? []));
        cut.Find("[data-testid=transactions-filter-button]").Click();
        return cut;
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        return context;
    }
}