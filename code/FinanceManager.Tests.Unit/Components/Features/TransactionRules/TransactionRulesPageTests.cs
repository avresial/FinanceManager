using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.TransactionRules.Components;
using FinanceManager.Components.Features.TransactionRules.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.TransactionRules;
using FinanceManager.Domain.TransactionRules.Dtos;
using FinanceManager.Domain.TransactionRules.Models;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.TransactionRules;

[Trait("Category", "Unit")]
public sealed class TransactionRulesPageTests : IAsyncDisposable
{
    private const string _script = "./_content/FinanceManager.Components/Features/TransactionRules/Components/TransactionRulesPage.razor.js";

    private readonly BunitContext _context = new();
    private readonly ManualTimeProvider _clock = new();
    private readonly StatusMessages _messages;
    private readonly TransactionRulesApi _api = new();
    private readonly BunitJSInterop _page;

    public TransactionRulesPageTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _page = _context.JSInterop.SetupModule(_script).SetupModule("attach", _ => true);
        _page.Mode = JSRuntimeMode.Loose;
        _context.Services.AddMudServices();
        _messages = _context.AddStatusMessages(_clock);
        _context.Services.AddSingleton<TimeProvider>(_clock);
        HttpClient client = new(_api) { BaseAddress = new("http://localhost/") };
        _context.Services.AddSingleton(new TransactionRuleHttpClient(client));
        _context.Services.AddSingleton(new FinancialLabelHttpClient(client));

        Add("Tram names", [Contractor("Orbitleaf")], [new() { Type = "NormalizeContractor", Value = "Orbitleaf Transit" }]);
        Add("Daily travel", [Contractor("Orbitleaf Transit")], [Labels("Transport")]);
        Add("Lunch", [Contractor("Lemon Kite")], [Labels("Dining", "Travel")]);
    }

    private NavigationManager Navigation => _context.Services.GetRequiredService<NavigationManager>();

    private string Message => _messages.Current?.Text ?? string.Empty;

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    // ---- The list

    [Fact]
    public void List_ShowsTheRulesInOrder_EachAsOneSentence()
    {
        _api.Rules[1] = _api.Rules[1] with { StopProcessing = true, IsEnabled = false };
        _api.Rules.Reverse();

        var page = Render();

        Assert.Equal(["Tram names", "Daily travel", "Lunch"], Names(page));
        Assert.Equal(["1", "2", "3"], page.FindAll("[data-arrange-number]").Select(number => number.TextContent));
        Assert.Equal("Contractor contains “Orbitleaf” then→rename contractor to “Orbitleaf Transit”", Sentence(page, 0));
        Assert.Equal("Contractor contains “Orbitleaf Transit” then→add label Transport, then stop", Sentence(page, 1));
        Assert.Equal("Contractor contains “Lemon Kite” then→add labels Dining, Travel", Sentence(page, 2));
        Assert.Equal(["true", "false", "true"], page.FindAll(".rule-row [role=switch]").Select(IsOn));
    }

    [Fact]
    public void Title_IsInTheAppBar()
    {
        var appBar = _context.Render<SectionOutlet>(parameters => parameters.Add(x => x.SectionName, "page-title"));

        _context.Render<TransactionRulesPage>();

        Assert.Equal("Transaction automation", appBar.Find("h1").TextContent);
    }

    [Fact]
    public async Task Loading_ShowsPlaceholders_AndNothingCanBeOpenedYet()
    {
        var gate = _api.Hold("list");
        var page = _context.Render<TransactionRulesPage>();

        Assert.NotNull(page.Find("[role=status][aria-label='Loading rules']"));
        Assert.All(page.FindAll(".rule-tool"), tool => Assert.True(tool.HasAttribute("disabled")));

        await page.InvokeAsync(gate.SetResult);
        page.WaitForAssertion(() => Assert.Equal(3, Names(page).Length));
        Assert.Empty(page.FindAll("[role=status]"));
    }

    [Fact]
    public async Task LoadFails_SaysSo_InsteadOfNoRules_AndTriesAgain()
    {
        _api.Failing.Add("list");
        var page = _context.Render<TransactionRulesPage>();
        page.WaitForAssertion(() => Assert.Contains("Couldn’t load the rules", page.Markup));
        Assert.DoesNotContain("No rules yet", page.Markup);
        Assert.Null(_messages.Current);

        _api.Failing.Clear();
        await PressAsync(page, "Try again");

        page.WaitForAssertion(() => Assert.Equal(3, Names(page).Length));
    }

    [Fact]
    public async Task NoRules_OffersOnlyToAddOne()
    {
        _api.Rules.Clear();
        var page = _context.Render<TransactionRulesPage>();
        page.WaitForAssertion(() => Assert.Contains("No rules yet", page.Markup));
        Assert.Empty(page.FindAll(".rule-tool"));

        await PressAsync(page, "New rule");

        page.WaitForAssertion(() => Assert.Equal("New rule", Title(page)));
    }

    [Fact]
    public async Task Refresh_ShowsWhatChangedElsewhere_AndKeepsTheListWhenItFails()
    {
        var page = Render();
        _api.Rules[0] = _api.Rules[0] with { Name = "Trams" };
        await PressAsync(page, "Refresh");
        page.WaitForAssertion(() => Assert.Equal("Trams", Names(page)[0]));

        _api.Failing.Add("list");
        await PressAsync(page, "Refresh");
        page.WaitForAssertion(() => Assert.Equal("Couldn’t refresh the rules.", Message));
        Assert.Equal(3, Names(page).Length);

        _api.Failing.Clear();
        _api.Rules[0] = _api.Rules[0] with { Name = "Tram names" };
        await page.InvokeAsync(() => _messages.PressAsync());
        page.WaitForAssertion(() => Assert.Equal("Tram names", Names(page)[0]));
    }

    [Fact]
    public async Task Refresh_AnsweredAfterAChange_DoesNotTakeThatBack_AndReadsAgain()
    {
        var page = Render();
        _api.Rules[1] = _api.Rules[1] with { Name = "Changed elsewhere" };
        var gate = _api.Hold("list");
        var refresh = PressAsync(page, "Refresh");
        await ToggleAsync(page, 0);

        await page.InvokeAsync(gate.SetResult);
        await refresh;

        Assert.Equal("false", IsOn(Switch(page, 0)));
        Assert.Equal(3, _api.Count("list"));
        Assert.Equal("Changed elsewhere", Names(page)[1]);
    }

    // ---- On and off

    [Fact]
    public async Task Switch_SavesAtOnce_AndCanBeUndone()
    {
        var page = Render();

        await ToggleAsync(page, 0);

        Assert.Equal("Tram names turned off.", Message);
        Assert.False(_api.Rules[0].IsEnabled);
        Assert.Null(Navigation.Uri.Split('?').ElementAtOrDefault(1));

        await page.InvokeAsync(() => _messages.PressAsync());

        page.WaitForAssertion(() => Assert.Equal("Tram names turned on.", Message));
        Assert.True(_api.Rules[0].IsEnabled);
        Assert.Equal("true", IsOn(Switch(page, 0)));
    }

    [Fact]
    public async Task Switch_ChangesWhileTheServerIsStillAsked_AndIgnoresASecondPress()
    {
        var page = Render();
        var gate = _api.Hold("enabled");

        var toggling = ToggleAsync(page, 0);
        page.WaitForAssertion(() => Assert.Equal("true", Switch(page, 0).GetAttribute("aria-busy")));
        Assert.Equal("false", IsOn(Switch(page, 0)));
        await ToggleAsync(page, 0);
        await page.InvokeAsync(gate.SetResult);
        await toggling;

        Assert.Equal(1, _api.Count("enabled"));
        Assert.Null(Switch(page, 0).GetAttribute("aria-busy"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchFails_GoesBack_AndCanBeTriedAgain(bool isLost)
    {
        var page = Render();
        (isLost ? _api.Lost : _api.Failing).Add("enabled");
        var before = _api.Rules[0];

        await ToggleAsync(page, 0);
        Assert.Equal("Couldn’t turn Tram names off.", Message);
        // An answer that was lost: the server has made the change, and the list is read again to find out.
        page.WaitForAssertion(() => Assert.Equal(_api.Rules[0].IsEnabled ? "true" : "false", IsOn(Switch(page, 0))));
        Assert.Equal(isLost, before != _api.Rules[0]);

        _api.Lost.Clear();
        _api.Failing.Clear();
        await page.InvokeAsync(() => _messages.PressAsync());
        page.WaitForAssertion(() => Assert.Equal("false", IsOn(Switch(page, 0))));
    }

    [Fact]
    public async Task RuleWithoutConditions_SaysWhatTurningItOnMeans()
    {
        Add("Everything", [], [Labels("Travel")], isEnabled: false);
        var page = Render();
        Assert.StartsWith("Every transaction then", Sentence(page, 3));

        await ToggleAsync(page, 3);

        Assert.Equal("Everything now changes every new transaction.", Message);
        await page.InvokeAsync(() => _messages.PressAsync());
        page.WaitForAssertion(() => Assert.False(_api.Rules[3].IsEnabled));
    }

    // ---- Order

    [Fact]
    public async Task Arrows_MoveARule_AndKeepTheFocusOnIt()
    {
        var page = Render();
        Assert.True(Spot(page, $"up-{_api.Rules[0].Id}").HasAttribute("disabled"));
        Assert.True(Spot(page, $"down-{_api.Rules[2].Id}").HasAttribute("disabled"));
        var id = _api.Rules[0].Id;

        await PressSpotAsync(page, $"down-{id}");

        Assert.Equal(["Daily travel", "Tram names", "Lunch"], Names(page));
        Assert.Equal(["Daily travel", "Tram names", "Lunch"], _api.Order);
        page.WaitForAssertion(() => Assert.Equal([$"down-{id}", $"up-{id}"], _page.Invocations["focusFirst"][^1].Arguments));
    }

    [Fact]
    public async Task Drag_MovesTheRow_AndSavesWhenItIsDropped()
    {
        var page = Render();
        var list = page.FindComponent<RuleList>().Instance;
        var (first, last) = (_api.Rules[0].Id.ToString(), _api.Rules[2].Id.ToString());

        await page.InvokeAsync(() => list.PlaceCardAsync(first, last));
        Assert.Equal(["Daily travel", "Lunch", "Tram names"], Names(page));
        Assert.Equal(0, _api.Count("reorder"));

        await page.InvokeAsync(() => list.DropCard(first));
        Assert.Equal(["Daily travel", "Lunch", "Tram names"], _api.Order);

        // Dropped where it was picked up.
        await page.InvokeAsync(() => list.DropCard(first));
        Assert.Equal(1, _api.Count("reorder"));
    }

    [Fact]
    public async Task QuickMoves_SendOnlyTheLastOrder()
    {
        var page = Render();
        var gate = _api.Hold("reorder");
        var id = _api.Rules[0].Id;

        var first = PressSpotAsync(page, $"down-{id}");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("reorder")));
        var second = PressSpotAsync(page, $"down-{id}");
        var third = PressSpotAsync(page, $"up-{_api.Rules[2].Id}");
        await page.InvokeAsync(gate.SetResult);
        await Task.WhenAll(first, second, third);

        Assert.Equal(2, _api.Count("reorder"));
        Assert.Equal(Names(page), _api.Order);
        Assert.Equal(["Lunch", "Daily travel", "Tram names"], _api.Order);
    }

    [Fact]
    public async Task MoveAndBack_WhileTheFirstOrderIsOnItsWay_SendsTheOldOrderAgain()
    {
        var page = Render();
        var gate = _api.Hold("reorder");
        var id = _api.Rules[0].Id;

        var down = PressSpotAsync(page, $"down-{id}");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("reorder")));
        var up = PressSpotAsync(page, $"up-{id}");
        await page.InvokeAsync(gate.SetResult);
        await Task.WhenAll(down, up);

        Assert.Equal(["Tram names", "Daily travel", "Lunch"], Names(page));
        Assert.Equal(Names(page), _api.Order);
    }

    [Fact]
    public async Task OrderFails_GoesBackToTheSavedOne()
    {
        _api.Failing.Add("reorder");
        var page = Render();
        // The list that is read again would bring the order back, too.
        var gate = _api.Hold("list");

        var moving = PressSpotAsync(page, $"down-{_api.Rules[0].Id}");

        page.WaitForAssertion(() => Assert.Equal("Couldn’t save the order.", Message));
        page.WaitForAssertion(() => Assert.Equal(["Tram names", "Daily travel", "Lunch"], Names(page)));
        await page.InvokeAsync(gate.SetResult);
        await moving;
    }

    [Fact]
    public async Task MoveAndBack_WhenTheFirstOrderGetsNoAnswer_StillSavesWhatIsShown()
    {
        var page = Render();
        var gate = _api.Hold("reorder");
        _api.Lost.Add("reorder");
        var id = _api.Rules[0].Id;
        var down = PressSpotAsync(page, $"down-{id}");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("reorder")));
        var up = PressSpotAsync(page, $"up-{id}");

        await page.InvokeAsync(gate.SetResult);
        await Task.WhenAll(down, up);

        Assert.Equal(2, _api.Count("reorder"));
        Assert.Equal(["Tram names", "Daily travel", "Lunch"], _api.Order);
        page.WaitForAssertion(() => Assert.Equal(_api.Order, Names(page)));
    }

    [Fact]
    public async Task Refresh_WaitsForEveryChange_AlsoForOneMadeMeanwhile()
    {
        var page = Render();
        var gate = _api.Hold("enabled");
        var first = ToggleAsync(page, 0);
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("enabled")));
        var refresh = PressAsync(page, "Refresh");
        var second = ToggleAsync(page, 1);

        await page.InvokeAsync(gate.SetResult);
        await Task.WhenAll(first, second, refresh);

        Assert.Equal(["enabled", "enabled", "list"], _api.Calls.Where(call => call != "labels").TakeLast(3));
        Assert.Equal(["false", "false", "true"], page.FindAll(".rule-row [role=switch]").Select(IsOn));
    }

    [Fact]
    public async Task Refresh_DuringADrag_LeavesTheRowWhereItIs()
    {
        var page = Render();
        var list = page.FindComponent<RuleList>().Instance;
        var id = _api.Rules[0].Id.ToString();
        await page.InvokeAsync(() => list.PlaceCardAsync(id, _api.Rules[2].Id.ToString()));

        await PressAsync(page, "Refresh");
        Assert.Equal(["Daily travel", "Lunch", "Tram names"], Names(page));

        await page.InvokeAsync(() => list.DropCard(id));
        Assert.Equal(["Daily travel", "Lunch", "Tram names"], _api.Order);
    }

    [Fact]
    public async Task Order_SettlesARuleThatIsDeletedMeanwhile_Too()
    {
        Add("Books", [Contractor("Cloudbud")], [Labels("Travel")]);
        var page = Render();
        await OpenAsync(page, 0);
        await PressSpotAsync(page, "delete", "Delete rule");
        await GoAsync(page, "TransactionRules");
        var gate = _api.Hold("delete");
        var moving = PressSpotAsync(page, $"down-{_api.Rules[1].Id}");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("delete")));
        await OpenAsync(page, 2);
        await PressSpotAsync(page, "delete", "Delete rule");

        await page.InvokeAsync(gate.SetResult);
        await moving;

        Assert.Equal(["Lunch", "Daily travel"], _api.Order);
        Assert.Equal(_api.Order, Names(page));
    }

    [Fact]
    public async Task Order_FirstSettlesADelete_BecauseTheServerWantsEveryRule()
    {
        var page = Render();
        await OpenAsync(page, 0);
        await PressSpotAsync(page, "delete", "Delete rule");

        await PressSpotAsync(page, $"down-{_api.Rules[1].Id}");

        Assert.Equal(["Lunch", "Daily travel"], _api.Order);
        Assert.Equal(["delete", "reorder"], _api.Calls.Where(call => call is "delete" or "reorder"));
    }

    // ---- Opening and closing

    [Fact]
    public async Task Card_ShowsTheRule_AndTheListStaysAsItIs()
    {
        var page = Render();
        var rows = page.FindAll(".rule-row").Count;

        await OpenAsync(page, 1);

        Assert.Equal("Rule 2", Title(page));
        Assert.Equal("Daily travel", Value(page, "name"));
        Assert.Equal("Orbitleaf Transit", Input(page, "Text").GetAttribute("value"));
        Assert.Equal("Remove Transport", page.Find(".label-chip").GetAttribute("aria-label"));
        Assert.True(Button(page, "Save").HasAttribute("disabled"));
        Assert.Equal("true", page.FindAll(".rule-open")[1].GetAttribute("aria-expanded"));
        Assert.Equal(rows, page.FindAll(".rule-row").Count);
        Assert.EndsWith($"?rule={_api.Rules[1].Id}", Navigation.Uri);
        Assert.Equal([true, "title"], _page.Invocations["placed"][^1].Arguments);
    }

    [Fact]
    public async Task List_IsCentered_UntilTheCardFirstOpens()
    {
        var page = Render();
        Assert.Contains("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await OpenAsync(page, 1);
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await GoAsync(page, "TransactionRules");
        Assert.False(IsOpen(page));
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);
    }

    [Fact]
    public async Task OpenRuleAgain_CloseButtonAndEscape_GoBackToTheList()
    {
        var page = Render();
        await OpenAsync(page, 1);

        await page.InvokeAsync(() => page.FindAll(".rule-open")[1].ClickAsync(new()));
        Assert.Single(_context.JSInterop.Invocations["history.back"]);

        // What the browser does then.
        await GoAsync(page, "TransactionRules");
        Assert.Equal([false, $"rule-{_api.Rules[1].Id}", false], _page.Invocations["placed"][^1].Arguments);

        await OpenAsync(page, 0);
        await page.InvokeAsync(page.Instance.OnEscapeAsync);
        Assert.Equal(2, _context.JSInterop.Invocations["history.back"].Count);
        await GoAsync(page, "TransactionRules");

        await OpenAsync(page, 0);
        await page.InvokeAsync(() => page.Find(".fm-rules-close").ClickAsync(new()));
        Assert.Equal(3, _context.JSInterop.Invocations["history.back"].Count);
    }

    [Fact]
    public void Link_OpensTheRule_AndOneThatIsGoneLeadsToTheList()
    {
        Navigation.NavigateTo($"TransactionRules?rule={_api.Rules[2].Id}");
        var page = Render();
        Assert.Equal("Rule 3", Title(page));

        Navigation.NavigateTo($"TransactionRules?rule={Guid.NewGuid()}");
        page.WaitForAssertion(() => Assert.EndsWith("/TransactionRules", Navigation.Uri));
        page.WaitForAssertion(() => Assert.False(IsOpen(page)));
    }

    [Fact]
    public async Task UnsavedChanges_AreAskedAbout_AndStayWhenNotGivenUp()
    {
        var dialogs = _context.Render<MudDialogProvider>();
        var page = Render();
        await OpenAsync(page, 0);
        await TypeAsync(page, "name", "Trams");

        var leaving = page.InvokeAsync(() => page.FindAll(".rule-open")[1].ClickAsync(new()));
        await AnswerAsync(dialogs, "Keep editing");
        await leaving;
        Assert.Equal("Rule 1", Title(page));
        Assert.Equal("Trams", Value(page, "name"));
        page.WaitForAssertion(() => Assert.Single(_page.Invocations["restore"]));

        leaving = page.InvokeAsync(() => page.FindAll(".rule-open")[1].ClickAsync(new()));
        await AnswerAsync(dialogs, "Discard");
        await leaving;
        // bUnit finishes this navigation in the background and draws nothing for it.
        for (var attempt = 0; attempt < 500 && !IsAt(1); attempt++) await Task.Delay(10, Xunit.TestContext.Current.CancellationToken);
        Assert.True(IsAt(1));
        Assert.Equal(0, _api.Count("update"));

        bool IsAt(int place) => Navigation.Uri.EndsWith($"?rule={_api.Rules[place].Id}", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refresh_KeepsWhatIsTyped_ButShowsAChangedRuleOtherwise()
    {
        var page = Render();
        await OpenAsync(page, 0);
        _api.Rules[0] = _api.Rules[0] with { Name = "Changed elsewhere" };
        await PressAsync(page, "Refresh");
        page.WaitForAssertion(() => Assert.Equal("Changed elsewhere", Value(page, "name")));

        await TypeAsync(page, "name", "Mine");
        _api.Rules[0] = _api.Rules[0] with { Name = "Changed again" };
        await PressAsync(page, "Refresh");

        page.WaitForAssertion(() => Assert.Equal("Changed again", Names(page)[0]));
        Assert.Equal("Mine", Value(page, "name"));
    }

    [Fact]
    public async Task Refresh_AfterASwitch_LeavesTheOpenCardAlone()
    {
        var page = Render();
        await OpenAsync(page, 0);
        await ToggleAsync(page, 0);
        await PressAsync(page, "Test");
        page.WaitForAssertion(() => Assert.Contains("No matching transactions", page.Markup));

        // What the page holds is older than the date the server has set by now.
        _api.Rules[0] = _api.Rules[0] with { UpdatedAt = DateTime.UnixEpoch.AddDays(1) };
        await PressAsync(page, "Refresh");

        Assert.Equal(2, _api.Count("list"));
        Assert.Contains("No matching transactions", page.Markup);
    }

    // ---- Changing a rule

    [Fact]
    public async Task NewRule_IsOn_AndComesLast()
    {
        var page = Render();
        await OpenNewAsync(page);
        await TypeAsync(page, "name", "  Groceries ");
        await InputAsync(page, "Text", "Mossberry");
        await ChooseLabelAsync(page, "Groceries");

        await SubmitAsync(page);

        var created = _api.Created!;
        Assert.Equal(("Groceries", true, false), (created.Name, created.IsEnabled, created.StopProcessing));
        Assert.Equal("Mossberry", Assert.Single(created.Conditions).Pattern);
        Assert.Equal(["Groceries"], Assert.Single(created.Actions).Labels);
        Assert.Equal("Groceries", Names(page)[^1]);
        Assert.Equal("Rule created.", Message);
        Assert.Single(_context.JSInterop.Invocations["history.back"]);
        await GoAsync(page, "TransactionRules");
        Assert.Equal([false, $"rule-{_api.Rules[^1].Id}", true], _page.Invocations["placed"][^1].Arguments);
    }

    [Fact]
    public async Task NewRuleWithoutConditions_SaysWhatItMeans_AndUndoTurnsItOff()
    {
        var page = Render();
        await OpenNewAsync(page);
        await TypeAsync(page, "name", "Everything");
        await PressAsync(page, "Remove condition");
        await ChooseLabelAsync(page, "Travel");
        await SubmitAsync(page);
        Assert.Equal("Everything now changes every new transaction.", Message);

        await page.InvokeAsync(() => _messages.PressAsync());

        page.WaitForAssertion(() => Assert.Equal("Everything turned off.", Message));
        Assert.False(_api.Rules[^1].IsEnabled);
    }

    [Fact]
    public async Task Save_SendsTheWholeRule_AndLeavesItOff()
    {
        _api.Rules[0] = _api.Rules[0] with { IsEnabled = false };
        var page = Render();
        await OpenAsync(page, 0);

        await TypeAsync(page, "name", "Trams");
        await page.InvokeAsync(() => page.Find("[aria-label='Match case']").ClickAsync(new()));
        await page.InvokeAsync(() => page.Find("form [role=switch]").ClickAsync(new()));
        await PressAsync(page, "Add a condition");
        await ChangeAsync(page, "Condition", 1, "Amount");
        await ChangeAsync(page, "Comparison", 0, "Between");
        await InputAsync(page, "Lowest amount", "10");
        await InputAsync(page, "Highest amount", "1,250.50");
        await PressAsync(page, "Add an action");
        await ChangeAsync(page, "Action", 1, "RemoveLabels");
        await SubmitAsync(page);

        var updated = _api.Updated!;
        Assert.Equal(("Trams", false, true), (updated.Name, updated.IsEnabled, updated.StopProcessing));
        Assert.False(updated.Conditions[0].IgnoreCase);
        Assert.Equal((10m, 1250.50m), (updated.Conditions[1].MinAmount!.Value, updated.Conditions[1].MaxAmount!.Value));
        Assert.Equal("Orbitleaf Transit", updated.Actions[0].Value);
        Assert.True(updated.Actions[1].ReplaceExisting);
        Assert.Empty(updated.Actions[1].Labels);
        Assert.Equal("Rule saved.", Message);
        Assert.Equal("Trams", Names(page)[0]);
    }

    [Fact]
    public async Task ConditionsCanAllGo_ButOneActionStays()
    {
        var page = Render();
        await OpenAsync(page, 0);
        Assert.True(page.Find("[aria-label='Remove action']").HasAttribute("disabled"));

        await PressAsync(page, "Remove condition");
        Assert.Contains("Every transaction", page.Find("form").TextContent);
        await SubmitAsync(page);

        Assert.Empty(_api.Updated!.Conditions);
        Assert.StartsWith("Every transaction", Sentence(page, 0));
    }

    [Fact]
    public async Task ConditionTypes_AreTheFourThatExist()
    {
        var page = Render();
        await OpenNewAsync(page);

        Assert.Equal(["Contractor", "Description", "Amount", "Direction"], page.Find("select[aria-label=Condition]").QuerySelectorAll("option").Select(option => option.TextContent));
        Assert.Equal(["contains", "equals", "starts with", "ends with", "matches pattern"], page.Find("select[aria-label=Match]").QuerySelectorAll("option").Select(option => option.TextContent));
        Assert.Equal("200", Spot(page, "name").GetAttribute("maxlength"));
    }

    [Fact]
    public async Task MissingInput_IsNamedAtItsField_AndNothingIsSent()
    {
        var page = Render();
        await OpenNewAsync(page);

        await SubmitAsync(page);

        Assert.Equal(["Give the rule a name.", "Enter the text to look for.", "Choose a label."], page.FindAll("form .rules-error").Select(error => error.TextContent));
        Assert.Equal("true", Spot(page, "name").GetAttribute("aria-invalid"));
        page.WaitForAssertion(() => Assert.Equal("name", _page.Invocations["focus"][^1].Arguments[0]));
        Assert.Equal(0, _api.Count("create"));

        await TypeAsync(page, "name", "N");
        Assert.Equal(2, page.FindAll("form .rules-error").Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefusedSave_ShowsTheReason_AndKeepsTheInput(bool isNew)
    {
        _api.Refusal = "A regular expression is too long.";
        var page = Render();
        await (isNew ? OpenNewAsync(page) : OpenAsync(page, 1));
        await TypeAsync(page, "name", "Kept");
        await InputAsync(page, "Text", "Kept too");
        if (isNew) await ChooseLabelAsync(page, "Dining");

        await SubmitAsync(page);

        Assert.Equal("A regular expression is too long.", page.Find(".rules-card-foot [role=alert]").TextContent);
        Assert.Equal("Kept", Value(page, "name"));
        Assert.True(IsOpen(page));
        Assert.False(Button(page, isNew ? "Create" : "Save").HasAttribute("disabled"));
        Assert.Null(_messages.Current);
        Assert.Equal(3, Names(page).Length);
        Assert.Single(_page.Invocations["restore"]);
    }

    [Fact]
    public async Task LostAnswerToANewRule_SaysToLook_AndReadsTheListAgain()
    {
        _api.Lost.Add("create");
        var page = Render();
        await OpenNewAsync(page);
        await TypeAsync(page, "name", "Books");
        await InputAsync(page, "Text", "Cloudbud");
        await ChooseLabelAsync(page, "Travel");

        await SubmitAsync(page);

        Assert.Equal("No answer from the server. Look for the rule in the list before you try again.", page.Find(".rules-card-foot [role=alert]").TextContent);
        page.WaitForAssertion(() => Assert.Equal("Books", Names(page)[^1]));
        Assert.Equal("Books", Value(page, "name"));
    }

    [Fact]
    public async Task SwitchDuringASave_IsNotTakenBackByIt()
    {
        var page = Render();
        await OpenAsync(page, 0);
        await TypeAsync(page, "name", "Trams");
        var gate = _api.Hold("update");

        var saving = SubmitAsync(page);
        page.WaitForAssertion(() => Assert.Equal("Saving…", page.Find(".rules-button--primary").TextContent.Trim()));
        await page.InvokeAsync(page.Instance.OnEscapeAsync);
        Assert.Empty(_context.JSInterop.Invocations["history.back"]);
        var toggling = ToggleAsync(page, 0);
        Assert.Equal(0, _api.Count("enabled"));
        await page.InvokeAsync(gate.SetResult);
        await Task.WhenAll(saving, toggling);

        Assert.Equal(("Trams", false), (_api.Rules[0].Name, _api.Rules[0].IsEnabled));
        Assert.Equal("false", IsOn(Switch(page, 0)));
    }

    [Fact]
    public async Task Labels_CanBeFoundByTyping_WithTheKeyboardOnly()
    {
        var page = Render();
        await OpenNewAsync(page);
        page.WaitForAssertion(() => Assert.True(_api.Count("labels") == 2));

        await InputAsync(page, "Label", "tra");
        page.WaitForAssertion(() => Assert.Equal(["Transport", "Travel"], page.FindAll("[role=option]").Select(option => option.TextContent)));
        await KeyAsync(page, "ArrowDown");
        Assert.Equal(page.FindAll("[role=option]")[1].Id, Input(page, "Label").GetAttribute("aria-activedescendant"));
        await KeyAsync(page, "Enter");
        Assert.Equal(["Travel"], Chips(page));
        Assert.Empty(page.FindAll("[role=option]"));

        await InputAsync(page, "Label", "dining,");
        Assert.Equal(["Travel", "Dining"], Chips(page));
        await KeyAsync(page, "Backspace");
        Assert.Equal(["Travel"], Chips(page));
        await page.InvokeAsync(() => page.Find(".label-chip").ClickAsync(new()));
        Assert.Empty(Chips(page));
    }

    [Fact]
    public async Task UnknownLabel_IsRefusedHere_ButTakenWhenTheLabelsCannotBeRead()
    {
        var page = Render();
        await OpenNewAsync(page);
        page.WaitForAssertion(() => Assert.True(_api.Count("labels") == 2));
        await InputAsync(page, "Label", "Zoo");
        await SubmitAsync(page);
        Assert.Contains("There is no label “Zoo”.", page.Find("form").TextContent);
        await page.InvokeAsync(() => page.Find(".label-picker").FocusOutAsync(new()));
        Assert.Contains("There is no label “Zoo”.", page.Find("form").TextContent);

        _api.Failing.Add("labels");
        var other = _context.Render<TransactionRulesPage>();
        other.WaitForAssertion(() => Assert.Equal(3, Names(other).Length));
        await InputAsync(other, "Label", "Zoo");
        await KeyAsync(other, "Enter");
        Assert.Equal(["Zoo"], Chips(other));
    }

    // ---- Testing a rule on own transactions

    [Fact]
    public async Task Test_UsesWhatIsTyped_AndShowsBeforeAndAfter()
    {
        _api.TestResults =
        [
            new(1, new(2026, 11, 24), -16.2m, "PLN", Facts("Orbitleaf 008", "Ticket", "Dining"), Facts("Orbitleaf Transit", "Ticket", "Transport"), true),
            new(2, new(2026, 11, 20), 5m, "PLN", Facts("Orbitleaf Transit", ""), Facts("Orbitleaf Transit", ""), false),
        ];
        var page = Render();
        await OpenNewAsync(page);
        await InputAsync(page, "Text", "Orbitleaf");
        await ChooseLabelAsync(page, "Transport");

        await PressAsync(page, "Test");

        Assert.Equal("Orbitleaf", Assert.Single(_api.Tested!.Conditions).Pattern);
        Assert.NotEmpty(_api.Tested.Name);
        var results = page.FindAll(".rule-results .rule-transaction").Select(Text).ToList();
        Assert.Equal("Orbitleaf Transit Transport 24 Nov 2026 · Ticket · was Orbitleaf 008 · was Dining-16.20 PLN", results[0]);
        Assert.Equal("Orbitleaf Transit No labels 20 Nov 2026 · No description · no change+5.00 PLN", results[1]);
        Assert.Equal(0, _api.Count("create"));

        await InputAsync(page, "Text", "Other");
        Assert.Empty(page.FindAll(".rule-transaction"));
    }

    [Fact]
    public async Task Test_WithoutAMatchOrAnAnswer_SaysSo()
    {
        var page = Render();
        await OpenAsync(page, 0);
        await PressAsync(page, "Test");
        Assert.Equal("No matching transactions", Text(page.Find(".rule-results")));

        _api.Failing.Add("test");
        await PressAsync(page, "Test");
        Assert.Equal("Couldn’t test the rule. Try again.", page.Find(".rules-card-foot [role=alert]").TextContent);
        Assert.Empty(Text(page.Find(".rule-results")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LateTestResult_IsNotShownForSomethingElse(bool opensAnother)
    {
        _api.TestResults = [new(1, new(2026, 11, 24), -16.2m, "PLN", Facts("A", "B"), Facts("C", "B"), true)];
        var page = Render();
        await OpenAsync(page, 0);
        var gate = _api.Hold("test");
        var testing = PressAsync(page, "Test");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("test")));

        if (opensAnother) await OpenAsync(page, 1);
        else await TypeAsync(page, "name", "Changed");
        await page.InvokeAsync(gate.SetResult);
        await testing;

        Assert.Empty(page.FindAll(".rule-transaction"));
        Assert.Equal("Test", page.Find(".rules-button--accent").TextContent);
    }

    // ---- Deleting

    [Fact]
    public async Task Delete_CanBeUndone_AndReachesTheServerAfterThat()
    {
        var page = Render();
        await OpenAsync(page, 1);
        await TypeAsync(page, "name", "Not saved");

        await PressSpotAsync(page, "delete", "Delete rule");
        Assert.Equal(["Tram names", "Lunch"], Names(page));
        Assert.Equal("Daily travel deleted.", Message);
        Assert.Single(_context.JSInterop.Invocations["history.back"]);
        await GoAsync(page, "TransactionRules");
        Assert.Equal([false, $"rule-{_api.Rules[2].Id}", true], _page.Invocations["placed"][^1].Arguments);

        await page.InvokeAsync(() => _messages.PressAsync());
        page.WaitForAssertion(() => Assert.Equal(["Tram names", "Daily travel", "Lunch"], Names(page)));
        Assert.Equal(0, _api.Count("delete"));

        await OpenAsync(page, 1);
        await PressSpotAsync(page, "delete", "Delete rule");
        await page.InvokeAsync(() => _clock.Advance(StatusMessagesSetup.UndoTime));
        page.WaitForAssertion(() => Assert.Equal(["Tram names", "Lunch"], _api.Order));
    }

    [Fact]
    public async Task LateSwitch_DoesNotTakeTheUndoOfADeleteAway()
    {
        var page = Render();
        var gate = _api.Hold("enabled");
        var toggling = ToggleAsync(page, 0);
        await OpenAsync(page, 1);
        await PressSpotAsync(page, "delete", "Delete rule");

        await page.InvokeAsync(gate.SetResult);
        await toggling;

        Assert.False(_api.Rules[0].IsEnabled);
        Assert.Equal("Daily travel deleted.", Message);
        Assert.Equal(0, _api.Count("delete"));
    }

    [Fact]
    public async Task LateRun_IsToldAfterTheUndoOfADelete()
    {
        var page = Render();
        await PressAsync(page, "Run on saved transactions");
        var gate = _api.Hold("apply");
        var running = PressAsync(page, "Run");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("apply")));
        await OpenAsync(page, 1);
        await PressSpotAsync(page, "delete", "Delete rule");

        await page.InvokeAsync(gate.SetResult);
        await running;
        Assert.Equal("Daily travel deleted.", Message);

        await page.InvokeAsync(() => _clock.Advance(StatusMessagesSetup.UndoTime));
        page.WaitForAssertion(() => Assert.Equal("1,240 transactions checked, 3 changed.", Message));
        Assert.Equal(1, _api.Count("delete"));
    }

    [Fact]
    public async Task DeleteFails_BringsTheRuleBack()
    {
        _api.Failing.Add("delete");
        var page = Render();
        await OpenAsync(page, 1);
        await PressSpotAsync(page, "delete", "Delete rule");

        await page.InvokeAsync(() => _messages.SendDeletesAsync());

        page.WaitForAssertion(() => Assert.Equal(["Tram names", "Daily travel", "Lunch"], Names(page)));
        Assert.Equal("Daily travel was not deleted. The server refused it.", Message);
    }

    [Fact]
    public async Task DeletingTheLastRule_ShowsThatThereAreNone()
    {
        _api.Rules.RemoveRange(1, 2);
        var page = Render(1);
        await OpenAsync(page, 0);

        await PressSpotAsync(page, "delete", "Delete rule");

        Assert.Contains("No rules yet", page.Markup);
    }

    // ---- Trying a transaction

    [Fact]
    public async Task Example_ShowsTheResultAndWhatEveryRuleDid()
    {
        _api.Answer = facts => new(Facts("", ""), Facts("Orbitleaf Transit", "Ticket", "Transport"),
        [
            Outcome("Tram names", TransactionRuleOutcomeStatus.Applied, true, contractor: "Orbitleaf Transit"),
            Outcome("Daily travel", TransactionRuleOutcomeStatus.StoppedProcessing, true, labels: ["Transport"]),
            Outcome("Lunch", TransactionRuleOutcomeStatus.SkippedAfterStop),
            Outcome("Off", TransactionRuleOutcomeStatus.SkippedDisabled),
            Outcome("Other", TransactionRuleOutcomeStatus.NotMatched),
            Outcome("Same", TransactionRuleOutcomeStatus.Applied),
        ], null);
        var page = Render();

        await PressAsync(page, "Try a transaction");

        page.WaitForAssertion(() => Assert.Equal("Orbitleaf Transit Transport Ticket", Text(page.Find(".rule-transaction"))));
        Assert.Equal(["1 Tram names “Orbitleaf Transit”", "2 Daily travel Transportstops", "3 Lunch Skipped", "4 Off Off", "5 Other No match", "6 Same No change"],
            page.FindAll(".rule-trail li").Select(Text));
        Assert.Equal(100m, _api.Asked!.Amount);
    }

    [Fact]
    public async Task Example_AnswersWhileTyping_ButOnlyAfterAPause()
    {
        var page = Render();
        await PressAsync(page, "Try a transaction");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("preview")));

        var typing = new[] { TypeAsync(page, "contractor", "Orb"), TypeAsync(page, "contractor", "Orbitleaf"), TypeAsync(page, "description", "Ticket"), TypeAsync(page, "amount", "16,20") };
        Assert.Equal(1, _api.Count("preview"));
        await page.InvokeAsync(() => _clock.Advance(300));
        await Task.WhenAll(typing);

        Assert.Equal(2, _api.Count("preview"));
        Assert.Equal(("Orbitleaf", "Ticket", 16.2m, TransactionDirection.Expense), (_api.Asked!.Contractor, _api.Asked.Description, _api.Asked.Amount, _api.Asked.Direction));
    }

    [Fact]
    public async Task Example_NeedsAnAmount()
    {
        var page = Render();
        await PressAsync(page, "Try a transaction");
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".rule-transaction")));

        await TypeAsync(page, "amount", "a lot");

        Assert.Equal("Enter an amount.", page.Find("#rule-example-error").TextContent);
        Assert.Empty(page.FindAll(".rule-transaction"));
        Assert.Equal(1, _api.Count("preview"));
    }

    [Fact]
    public async Task Example_AnswersAgain_WhenTheOrderOrASwitchChanges_AndADeleteIsUndone()
    {
        var page = Render();
        await OpenAsync(page, 2);
        await PressSpotAsync(page, "delete", "Delete rule");
        await GoAsync(page, "TransactionRules?rule=try");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("preview")));
        // Asking about the rules as they are shown makes the delete final.
        Assert.Equal(1, _api.Count("delete"));

        await ToggleAsync(page, 0);
        page.WaitForAssertion(() => Assert.Equal(2, _api.Count("preview")));
        await PressSpotAsync(page, $"down-{_api.Rules[0].Id}");
        page.WaitForAssertion(() => Assert.Equal(3, _api.Count("preview")));
        Assert.Equal(["enabled", "preview", "reorder", "preview"], _api.Calls.TakeLast(4));
        Assert.Equal("Try a transaction", Title(page));
    }

    [Fact]
    public async Task Example_AskedLastCounts_AndAFailureCanBeTriedAgain()
    {
        _api.Answer = facts => new(Facts("", ""), Facts(facts.Contractor, ""), [], null);
        var page = Render();
        var gate = _api.Hold("preview");
        var opening = PressAsync(page, "Try a transaction");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("preview")));
        var typing = TypeAsync(page, "contractor", "Second");
        await page.InvokeAsync(gate.SetResult);
        await page.InvokeAsync(() => _clock.Advance(300));
        await Task.WhenAll(opening, typing);
        page.WaitForAssertion(() => Assert.StartsWith("Second", Text(page.Find(".rule-transaction"))));

        _api.Failing.Add("preview");
        await ToggleAsync(page, 0);
        page.WaitForAssertion(() => Assert.Contains("Couldn’t try the rules.", page.Find(".rule-answer").TextContent));
        _api.Failing.Clear();
        await PressAsync(page, "Try again");
        page.WaitForAssertion(() => Assert.StartsWith("Second", Text(page.Find(".rule-transaction"))));
    }

    // ---- Running on saved transactions

    [Fact]
    public async Task Run_AsksOnce_ThenTellsHowManyChanged()
    {
        _api.Rules[0] = _api.Rules[0] with { IsEnabled = false };
        var page = Render();
        await PressAsync(page, "Run on saved transactions");
        page.WaitForAssertion(() => Assert.Equal("The 2 rules that are on change the cash transactions you have already saved. This can’t be undone.", Text(page.Find(".rules-card-body"))));
        Assert.Equal(0, _api.Count("apply"));

        await PressAsync(page, "Run");

        Assert.True(_api.Applied!.Confirmed);
        Assert.Equal("1,240 transactions checked, 3 changed.", Message);
        Assert.Single(_context.JSInterop.Invocations["history.back"]);
    }

    [Fact]
    public async Task Run_WithNoRuleOn_IsNotOffered()
    {
        for (var i = 0; i < 3; i++) _api.Rules[i] = _api.Rules[i] with { IsEnabled = false };
        var page = Render();

        await PressAsync(page, "Run on saved transactions");

        page.WaitForAssertion(() => Assert.True(Button(page, "Run").HasAttribute("disabled")));
        Assert.Contains("No rule is on.", page.Markup);
    }

    [Fact]
    public async Task Run_FirstSendsADelete_AndStopsWhenThatFails()
    {
        _api.Failing.Add("delete");
        var page = Render();
        await OpenAsync(page, 0);
        await PressSpotAsync(page, "delete", "Delete rule");
        await GoAsync(page, "TransactionRules?rule=run");

        await PressAsync(page, "Run");

        Assert.Equal(0, _api.Count("apply"));
        Assert.Equal("Tram names was not deleted. The server refused it.", Message);
    }

    [Fact]
    public async Task Run_StopsWhenASwitchBeforeItFails()
    {
        _api.Failing.Add("enabled");
        var page = Render();
        await PressAsync(page, "Run on saved transactions");
        var gate = _api.Hold("enabled");
        var switching = ToggleAsync(page, 0);
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("enabled")));
        var running = PressAsync(page, "Run");

        await page.InvokeAsync(gate.SetResult);
        await Task.WhenAll(switching, running);

        Assert.Equal(0, _api.Count("apply"));
        Assert.True(IsOpen(page));
        Assert.Equal("true", IsOn(Switch(page, 0)));
        Assert.False(Button(page, "Run").HasAttribute("disabled"));
    }

    [Fact]
    public async Task Example_ClosedWhileItWaits_LeavesTheUndoOfADelete()
    {
        var page = Render();
        var gate = _api.Hold("enabled");
        var switching = ToggleAsync(page, 0);
        await GoAsync(page, "TransactionRules?rule=try");
        await OpenAsync(page, 1);
        await PressSpotAsync(page, "delete", "Delete rule");

        await page.InvokeAsync(gate.SetResult);
        await switching;

        Assert.Equal("Daily travel deleted.", Message);
        Assert.Equal((0, 0), (_api.Count("delete"), _api.Count("preview")));
    }

    [Fact]
    public async Task RunFails_SaysSo_AndDoesNotRunTwiceAtOnce()
    {
        var page = Render();
        await PressAsync(page, "Run on saved transactions");
        page.WaitForAssertion(() => Assert.NotNull(Button(page, "Run")));
        var gate = _api.Hold("apply");
        var running = PressAsync(page, "Run");
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("apply")));
        await PressAsync(page, "Running…");
        Assert.Equal(1, _api.Count("apply"));

        _api.Failing.Add("apply");
        await page.InvokeAsync(gate.SetResult);
        await running;
        Assert.Equal("Couldn’t run the rules.", Message);

        _api.Failing.Clear();
        await page.InvokeAsync(() => _messages.PressAsync());
        page.WaitForAssertion(() => Assert.StartsWith("1,240 transactions", Message));
    }

    // ---- After the page was left

    [Theory]
    [InlineData("enabled")]
    [InlineData("reorder")]
    [InlineData("update")]
    [InlineData("apply")]
    [InlineData("list")]
    [InlineData("test")]
    [InlineData("preview")]
    public async Task LateAnswer_AfterThePageWasLeft_ChangesAndTellsNothing(string call)
    {
        foreach (var isFailure in new[] { false, true })
        {
            _api.Failing.Clear();
            var page = Render();
            await GoAsync(page, call is "update" or "test" ? $"TransactionRules?rule={_api.Rules[0].Id}" : call == "apply" ? "TransactionRules?rule=run" : "TransactionRules");
            if (call == "update") await TypeAsync(page, "name", $"Changed {isFailure}");
            _api.Calls.Clear();
            var gate = _api.Hold(call);
            var pending = call switch
            {
                "enabled" => ToggleAsync(page, 0),
                "reorder" => PressSpotAsync(page, $"down-{_api.Rules[0].Id}"),
                "update" => SubmitAsync(page),
                "apply" => PressAsync(page, "Run"),
                "list" => PressAsync(page, "Refresh"),
                "test" => PressAsync(page, "Test"),
                _ => PressAsync(page, "Try a transaction"),
            };
            Assert.True(SpinWait.SpinUntil(() => _api.Count(call) == 1, TimeSpan.FromSeconds(5)));
            _api.GivenUp.Clear();
            var steps = _context.JSInterop.Invocations["history.back"].Count;

            await _context.Renderer.Dispatcher.InvokeAsync(_context.DisposeComponentsAsync);
            Navigation.NavigateTo("Transactions");
            // bUnit finishes a navigation in the background.
            Assert.True(SpinWait.SpinUntil(() => Navigation.Uri.EndsWith("/Transactions", StringComparison.Ordinal), TimeSpan.FromSeconds(5)));
            // Nobody waits for these answers any more; a change still has to arrive.
            if (call is "test" or "preview") Assert.True(SpinWait.SpinUntil(() => _api.GivenUp.Contains(call), TimeSpan.FromSeconds(5)));
            else Assert.Empty(_api.GivenUp);
            if (isFailure) _api.Failing.Add(call);
            gate.SetResult();
            await pending;

            Assert.Null(_messages.Current);
            Assert.EndsWith("/Transactions", Navigation.Uri);
            Assert.Equal(steps, _context.JSInterop.Invocations["history.back"].Count);
        }
    }

    [Theory]
    [InlineData("reorder")]
    [InlineData("create")]
    [InlineData("apply")]
    [InlineData("list")]
    [InlineData("preview")]
    public async Task ChangeThatStillWaits_IsNotSentForTheNextUser(string call)
    {
        var page = Render();
        if (call == "create")
        {
            await OpenNewAsync(page);
            await TypeAsync(page, "name", "Books");
            await InputAsync(page, "Text", "Cloudbud");
            await ChooseLabelAsync(page, "Travel");
        }
        else if (call == "apply") await PressAsync(page, "Run on saved transactions");

        var gate = _api.Hold("enabled");
        var switching = ToggleAsync(page, 0);
        page.WaitForAssertion(() => Assert.Equal(1, _api.Count("enabled")));
        var before = _api.Count(call);
        var waiting = call switch
        {
            "reorder" => PressSpotAsync(page, $"down-{_api.Rules[0].Id}"),
            "create" => SubmitAsync(page),
            "apply" => PressAsync(page, "Run"),
            "preview" => PressAsync(page, "Try a transaction"),
            _ => PressAsync(page, "Refresh"),
        };

        if (call == "preview") page.WaitForAssertion(() => Assert.Equal("Try a transaction", Title(page)));

        await page.InvokeAsync(_messages.EndSession);
        await page.InvokeAsync(gate.SetResult);
        await Task.WhenAll(switching, waiting);
        // The example asks on its own, so nothing above waits for it.
        if (call == "preview") page.WaitForAssertion(() => Assert.Contains("Try again", page.Markup));

        Assert.Equal(before, _api.Count(call));
        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task Delete_IsStillSent_AfterThePageWasLeft()
    {
        var page = Render();
        await OpenAsync(page, 0);
        await PressSpotAsync(page, "delete", "Delete rule");

        await _context.Renderer.Dispatcher.InvokeAsync(_context.DisposeComponentsAsync);
        _clock.Advance(StatusMessagesSetup.UndoTime);

        SpinWait.SpinUntil(() => _api.Rules.Count == 2, TimeSpan.FromSeconds(5));
        Assert.Equal(["Daily travel", "Lunch"], _api.Order);
    }

    // ---- What the tests share

    private static TransactionRuleConditionDto Contractor(string text) => new() { Type = "Contractor", Pattern = text };

    private static TransactionRuleActionDto Labels(params string[] labels) => new() { Type = "SetLabels", Labels = [.. labels] };

    private static TransactionFacts Facts(string contractor, string description, params string[] labels) => new(contractor, description, 16.2m, TransactionDirection.Expense, labels);

    private static TransactionRuleOutcome Outcome(string name, TransactionRuleOutcomeStatus status, bool hasChanges = false, string? contractor = null, string[]? labels = null) =>
        new(Guid.NewGuid(), name, status, hasChanges, contractor, null, labels, status == TransactionRuleOutcomeStatus.StoppedProcessing);

    private void Add(string name, List<TransactionRuleConditionDto> conditions, List<TransactionRuleActionDto> actions, bool isEnabled = true) =>
        _api.Rules.Add(new(Guid.NewGuid(), name, _api.Rules.Count + 1, isEnabled, false, conditions, actions, DateTime.UnixEpoch, null));

    private IRenderedComponent<TransactionRulesPage> Render(int? count = null)
    {
        var page = _context.Render<TransactionRulesPage>();
        page.WaitForAssertion(() => Assert.Equal(count ?? _api.Rules.Count, Names(page).Length));
        return page;
    }

    private async Task GoAsync(IRenderedComponent<TransactionRulesPage> page, string address)
    {
        await page.InvokeAsync(() => Navigation.NavigateTo(address));
        page.WaitForAssertion(() => Assert.Equal(address.Contains('?', StringComparison.Ordinal), IsOpen(page)));
    }

    private static async Task OpenAsync(IRenderedComponent<TransactionRulesPage> page, int place)
    {
        await page.InvokeAsync(() => page.FindAll(".rule-open")[place].ClickAsync(new()));
        page.WaitForAssertion(() => Assert.Equal($"Rule {place + 1}", Title(page)));
        page.WaitForAssertion(() => Assert.True(IsOpen(page)));
    }

    private static async Task OpenNewAsync(IRenderedComponent<TransactionRulesPage> page)
    {
        await PressSpotAsync(page, "new");
        page.WaitForAssertion(() => Assert.Equal("New rule", Title(page)));
    }

    // Find and press in one dispatcher turn, so a render in between cannot replace the element.
    private static Task PressAsync(IRenderedComponent<TransactionRulesPage> page, string name) =>
        page.InvokeAsync(() => Button(page, name).ClickAsync(new()));

    private static Task PressSpotAsync(IRenderedComponent<TransactionRulesPage> page, string spot, string? name = null) =>
        page.InvokeAsync(() => (name is null ? Spot(page, spot) : Button(page, name)).ClickAsync(new()));

    private static Task ToggleAsync(IRenderedComponent<TransactionRulesPage> page, int place) =>
        page.InvokeAsync(() => Switch(page, place).ClickAsync(new()));

    private static Task SubmitAsync(IRenderedComponent<TransactionRulesPage> page) => page.InvokeAsync(() => page.Find("form").SubmitAsync());

    private static Task TypeAsync(IRenderedComponent<TransactionRulesPage> page, string spot, string text) =>
        page.InvokeAsync(() => Spot(page, spot).InputAsync(text));

    private static Task InputAsync(IRenderedComponent<TransactionRulesPage> page, string label, string text) =>
        page.InvokeAsync(() => Input(page, label).InputAsync(text));

    private static Task ChangeAsync(IRenderedComponent<TransactionRulesPage> page, string label, int place, string value) =>
        page.InvokeAsync(() => page.FindAll($"select[aria-label='{label}']")[place].ChangeAsync(value));

    private static Task KeyAsync(IRenderedComponent<TransactionRulesPage> page, string key) =>
        page.InvokeAsync(() => Input(page, "Label").KeyDownAsync(new KeyboardEventArgs { Key = key }));

    private static async Task ChooseLabelAsync(IRenderedComponent<TransactionRulesPage> page, string label)
    {
        await page.InvokeAsync(() => Input(page, "Label").ClickAsync(new()));
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("[role=option]"), option => option.TextContent == label));
        await page.InvokeAsync(() => page.FindAll("[role=option]").Single(option => option.TextContent == label).ClickAsync(new()));
    }

    private static async Task AnswerAsync(IRenderedComponent<MudDialogProvider> dialogs, string answer)
    {
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll(".mud-dialog")));
        await dialogs.InvokeAsync(() => dialogs.FindAll("button").Single(button => button.TextContent.Trim() == answer).ClickAsync(new()));
        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(".mud-dialog")));
    }

    private static IElement Button(IRenderedComponent<TransactionRulesPage> page, string name) =>
        page.FindAll("button").Single(button => (button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == name);

    private static IElement Spot(IRenderedComponent<TransactionRulesPage> page, string spot) => page.Find($"[data-spot='{spot}']");

    private static IElement Input(IRenderedComponent<TransactionRulesPage> page, string label) => page.Find($"input[aria-label='{label}']");

    private static IElement Switch(IRenderedComponent<TransactionRulesPage> page, int place) => page.FindAll(".rule-row [role=switch]")[place];

    private static string? IsOn(IElement element) => element.GetAttribute("aria-checked");

    private static bool IsOpen(IRenderedComponent<TransactionRulesPage> page) => !page.Find("#fm-rules-card").HasAttribute("inert");

    private static string? Value(IRenderedComponent<TransactionRulesPage> page, string spot) => Spot(page, spot).GetAttribute("value");

    private static string Title(IRenderedComponent<TransactionRulesPage> page) => page.Find("#fm-rules-card-title").TextContent;

    private static string[] Names(IRenderedComponent<TransactionRulesPage> page) => [.. page.FindAll(".rule-open > b").Select(name => name.TextContent)];

    private static string Sentence(IRenderedComponent<TransactionRulesPage> page, int place) => Text(page.FindAll(".rule-sentence")[place]);

    private static string[] Chips(IRenderedComponent<TransactionRulesPage> page) => [.. page.FindAll(".label-chip").Select(Text)];

    private static string Text(IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}