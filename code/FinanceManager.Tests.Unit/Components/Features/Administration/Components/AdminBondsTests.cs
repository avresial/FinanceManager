using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.Components.Bonds;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Tests.Unit.Components.Shared;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using System.Net;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public sealed class AdminBondsTests : IAsyncDisposable
{
    private const string _script = "./_content/FinanceManager.Components/Features/Administration/Components/AdminBonds.razor.js";
    private const string _notStored = "No answer came. Your change is not stored now, but may still arrive.";
    private const string _readAgain = "No answer came. This is the bond as it is stored now.";
    private const string _stale = "Not saved. This bond was changed in the meantime. Check it and try again.";
    private const string _notConfirmed = "The server did not confirm this change, so it may or may not have been made.";

    private readonly BunitContext _context = new();
    private readonly StatusMessages _messages;
    private readonly AdminBondsApi _api = new();
    private readonly BunitJSInterop _page;

    public AdminBondsTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _page = _context.JSInterop.SetupModule(_script).SetupModule("attach", _ => true);
        _page.Mode = JSRuntimeMode.Loose;
        _context.Services.AddMudServices();
        _messages = _context.AddStatusMessages();
        HttpClient client = new(_api) { BaseAddress = new("http://localhost/") };
        _context.Services.AddSingleton(new BondDetailsHttpClient(client));
        _context.Services.AddSingleton(new CurrencyHttpClient(client));
        _context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(new(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc)));

        Add(1, "Reed 26", "Westmere Isles", (11, "2026-07-14", 4.85m));
        Add(2, "Larch 38", "Alder Basin", (21, "2026-02-28", 4.25m), (22, "2027-02-28", 3.8m), (23, "2028-02-28", 5.15m));
        Add(3, "Birch 30", "Alder Basin", (31, "2028-02-28", 4.7m)).StartEmissionDate = new(2027, 3, 1);
    }

    // Asked for late: after the first request no service can be added.
    private NavigationManager Navigation => _context.Services.GetRequiredService<NavigationManager>();

    private IEnumerable<NavigationHistory> Visits => ((BunitNavigationManager)Navigation).History;

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    // ---- The list

    [Fact]
    public void Title_IsInTheAppBar()
    {
        var appBar = _context.Render<SectionOutlet>(parameters => parameters.Add(x => x.SectionName, "page-title"));

        _context.Render<AdminBonds>();

        Assert.Equal("Bonds", appBar.Find("h1").TextContent);
    }

    [Fact]
    public void List_ShowsNewestFirst_WithTheRateOfToday()
    {
        var page = Render();

        Assert.Equal(["Birch 30", "Larch 38", "Reed 26"], Names(page));
        Assert.EndsWith("Upcoming", Row(page, 3).TextContent.Trim());
        Assert.EndsWith("3.80%", Row(page, 2).TextContent.Trim());
        Assert.EndsWith("Ended", Row(page, 1).TextContent.Trim());
        Assert.Contains("125.00 PLN", Row(page, 2).TextContent);
    }

    [Fact]
    public async Task List_LoadFails_SaysSo_AndTriesAgain()
    {
        _api.FailsReads = true;
        var page = _context.Render<AdminBonds>();
        page.WaitForAssertion(() => Assert.Contains("Couldn’t load bonds.", page.Find(".fm-bonds-none").TextContent));
        Assert.Null(_messages.Current);
        Assert.True(Spot(page, "add").HasAttribute("disabled"));

        _api.FailsReads = false;
        await Button(page, "Try again").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Equal(3, Names(page).Length));
    }

    [Fact]
    public async Task Search_FindsNameAndIssuer_AndCanBeCleared()
    {
        var page = Render();

        Spot(page, "search").Input(" larch ");
        Assert.Equal(["Larch 38"], Names(page));
        Spot(page, "search").Input("ALDER");
        Assert.Equal(["Birch 30", "Larch 38"], Names(page));
        Spot(page, "search").Input("nothing");
        Assert.Contains("No matching bonds.", page.Markup);

        await Button(page, "Clear search").ClickAsync(new());
        Assert.Equal(3, Names(page).Length);
        Assert.Equal("search", LastFocus());
    }

    [Fact]
    public async Task List_LongerThanAPage_ShowsMoreOnRequest()
    {
        for (var id = 10; id < 40; id++) Add(id, $"Elm {id}", "Alder Basin", (id * 10, "2030-01-01", 1));
        var page = Render();
        Assert.Equal(20, Names(page).Length);

        await Button(page, "Show more").ClickAsync(new());

        Assert.Equal(33, Names(page).Length);
        Assert.Equal("bond-19", LastFocus());
    }

    // ---- Opening and closing

    [Fact]
    public async Task Open_ShowsTheRates_AndKeepsTheListAsItIs()
    {
        var page = Render();
        var before = page.Find(".fm-bonds-list").TextContent;

        await Row(page, 2).ClickAsync(new());

        Assert.EndsWith("Admin/Bonds?bond=2", Navigation.Uri);
        Assert.Equal("true", Row(page, 2).GetAttribute("aria-expanded"));
        Assert.Equal(["1 Mar 2025 – 28 Feb 2026", "1 Mar 2026 – 28 Feb 2027", "1 Mar 2027 – 28 Feb 2028"], Periods(page));
        Assert.Contains("Today", Spot(page, "rate-22").TextContent);
        Assert.Contains("No interest after 28 Feb 2028.", page.Markup);
        Assert.Equal(before, page.Find(".fm-bonds-list").TextContent);
        Assert.Equal("title", LastFocus());
    }

    [Theory]
    [InlineData("99")]
    [InlineData("oops")]
    [InlineData("")]
    public void Link_ToNoBond_LeadsToTheList(string bond)
    {
        var page = Render($"?bond={bond}");
        Assert.EndsWith("Admin/Bonds", Navigation.Uri);
        Assert.Empty(page.FindAll(".fm-bonds-panel--open"));
    }

    [Fact]
    public async Task Close_AfterOpeningFromTheList_GoesOneStepBack()
    {
        var page = Render();
        await Row(page, 2).ClickAsync(new());
        await Row(page, 3).ClickAsync(new());

        await page.Find(".fm-bonds-close").ClickAsync(new());
        // Going back takes a moment; a second press must not take a second step.
        await page.Find(".fm-bonds-close").ClickAsync(new());

        Assert.Single(_context.JSInterop.Invocations["history.back"]);
    }

    [Fact]
    public async Task Escape_GoesFromChangingToReading_AndThenToTheList()
    {
        var page = Render("?bond=2");
        await Spot(page, "rate-22").ClickAsync(new());

        await page.InvokeAsync(page.Instance.OnEscapeAsync);
        Assert.Empty(page.FindAll(".fm-bond-editor"));
        Assert.Equal("rate-22", LastFocus());

        await page.InvokeAsync(page.Instance.OnEscapeAsync);
        Assert.EndsWith("Admin/Bonds", Navigation.Uri);
    }

    [Fact]
    public async Task List_IsCentered_UntilTheCardFirstOpens()
    {
        var page = Render();
        Assert.Contains("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await Row(page, 2).ClickAsync(new());
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await page.InvokeAsync(() => Navigation.NavigateTo("Admin/Bonds"));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".fm-bonds-panel--open")));
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);
    }

    // ---- Changing rates

    [Theory]
    [InlineData("4,25")]
    [InlineData("4.25")]
    [InlineData(" 4,25% ")]
    public async Task Rate_ChangedWithEnter_IsSavedInOneCall(string typed)
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, typed);
        await Enter(Percent(page));

        Assert.Equal("PUT /api/BondDetails/2/calculation-methods/22", Assert.Single(_api.Changes));
        Assert.Equal(0.0425m, StoredRate(22).Rate);
        Assert.Equal("Saved.", Message(page));
        Assert.Empty(page.FindAll(".fm-bond-editor"));
        Assert.EndsWith("4.25%", Row(page, 2).TextContent.Trim());
        Assert.Equal("rate-22", LastFocus());
    }

    [Fact]
    public async Task Rate_Undone_IsAsBefore()
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "9");
        await Enter(Percent(page));
        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal(0.038m, StoredRate(22).Rate);
        Assert.Equal("Change undone.", Message(page));
        Assert.EndsWith("3.80%", Row(page, 2).TextContent.Trim());
    }

    [Fact]
    public async Task NewRate_SavedWithEnter_OffersTheNextYear()
    {
        var page = Render("?bond=2");
        await Spot(page, "add-rate").ClickAsync(new());
        Assert.Equal("2029-02-28", LastDay(page).GetAttribute("value"));

        Percent(page).Input("5");
        await Enter(Percent(page));

        Assert.Equal("POST /api/BondDetails/2/calculation-methods", Assert.Single(_api.Changes));
        Assert.Equal("2030-02-28", LastDay(page).GetAttribute("value"));
        Assert.Equal(string.Empty, Percent(page).GetAttribute("value"));
        Assert.Equal(4, Periods(page).Length);

        Percent(page).Input("5");
        await Button(page, "Save").ClickAsync(new());

        Assert.Empty(page.FindAll(".fm-bond-editor"));
        Assert.Equal("Saved.", Message(page));
    }

    [Fact]
    public async Task Rate_Removed_SaysWhatAppliesNow_AndComesBackWithUndo()
    {
        var page = Render("?bond=2");
        await Spot(page, "rate-22").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());

        Assert.Equal("5.15% now applies from 1 Mar 2026 through 28 Feb 2028.", Message(page));
        Assert.EndsWith("5.15%", Row(page, 2).TextContent.Trim());

        await page.InvokeAsync(_messages.PressAsync);
        Assert.EndsWith("3.80%", Row(page, 2).TextContent.Trim());
    }

    [Fact]
    public async Task LastRate_CannotBeRemoved()
    {
        var page = Render("?bond=1");
        await Spot(page, "rate-11").ClickAsync(new());
        Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent.Trim() == "Remove");
    }

    [Theory]
    [InlineData("rate-22", true)]
    [InlineData("rate-23", false)]
    [InlineData("add-rate", false)]
    public async Task PastValuesNote_AppearsOnlyWhenTheyChange(string spot, bool isExpected)
    {
        var page = Render("?bond=2");
        await Spot(page, spot).ClickAsync(new());
        Assert.Equal(isExpected, page.Markup.Contains("Also changes past values", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0", "2028-02-28", "Enter a positive rate.")]
    [InlineData("-1", "2028-02-28", "Enter a positive rate.")]
    [InlineData("4.12345", "2028-02-28", "Use at most 4 decimals.")]
    [InlineData("4", "2027-02-28", "Date already used.")]
    [InlineData("4", "", "Check the last day.")]
    public async Task Rate_ThatCannotBeSaved_IsExplained_AndNotSent(string percent, string lastDay, string expected)
    {
        var page = Render("?bond=2");
        await EditRate(page, 23, percent);
        LastDay(page).Input(lastDay);
        await Enter(Percent(page));

        Assert.Equal(expected, page.Find(".fm-bond-editor .fm-bond-error").TextContent);
        Assert.Empty(_api.Changes);
    }

    [Theory]
    [InlineData("53000", "53,000.00% a year is unusually high.")]
    [InlineData("0.053", "0.053% a year is unusually low.")]
    public async Task Rate_Unusual_IsSavedOnlyOnceConfirmed(string percent, string expected)
    {
        var page = Render("?bond=2");
        var dialogs = _context.Render<MudDialogProvider>();
        await EditRate(page, 22, percent);

        var saving = Enter(Percent(page));
        dialogs.WaitForAssertion(() => Assert.Contains(expected, dialogs.Markup));
        await Enter(Percent(page));
        Assert.Single(dialogs.FindAll(".mud-dialog"));
        await Answer(dialogs, "Keep editing");
        await saving;
        Assert.Empty(_api.Changes);
        Assert.Equal(percent, Percent(page).GetAttribute("value"));
        Assert.StartsWith("percent-", LastFocus()?.ToString());

        saving = Enter(Percent(page));
        await Answer(dialogs, "Save anyway");
        await saving;
        Assert.Equal("PUT /api/BondDetails/2/calculation-methods/22", Assert.Single(_api.Changes));
        Assert.Equal(AdminBondRates.ParsePercent(percent) / 100, StoredRate(22).Rate);
    }

    [Fact]
    public async Task Rate_UnusualAndConfirmed_IsNotAskedAboutAgain_WhenTriedAgain()
    {
        var page = Render("?bond=2");
        var dialogs = _context.Render<MudDialogProvider>();
        await EditRate(page, 22, "30");
        _api.Refusal = (HttpStatusCode.TooManyRequests, "Details for nobody.");
        var saving = Enter(Percent(page));
        await Answer(dialogs, "Save anyway");
        await saving;
        Assert.Equal("Not saved.", Message(page));

        _api.Refusal = null;
        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal(0.3m, StoredRate(22).Rate);
    }

    // ---- Refused and lost

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, _notStored)]
    [InlineData(HttpStatusCode.TooManyRequests, "Not saved.")]
    public async Task Refused_KeepsTheInput_AndRetrySendsWhatIsTypedNow(HttpStatusCode status, string expected)
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "4");
        _api.Refusal = (status, "Details for nobody.");
        await Enter(Percent(page));

        Assert.Equal(expected, Message(page));
        Assert.Equal("4", Percent(page).GetAttribute("value"));

        _api.Refusal = null;
        Percent(page).Input("6");
        await page.InvokeAsync(_messages.PressAsync);
        Assert.Equal(0.06m, StoredRate(22).Rate);
        Assert.Equal("Saved.", Message(page));
    }

    [Fact]
    public async Task Refused_WithAReason_GivesIt()
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "4");
        _api.Refusal = (HttpStatusCode.Conflict, "Another rate already ends on 28 Feb 2027.");
        await Enter(Percent(page));

        Assert.Equal("Not saved. Another rate already ends on 28 Feb 2027.", Message(page));
        Assert.Equal("4", Percent(page).GetAttribute("value"));
    }

    [Fact]
    public async Task AnswerLost_ButChangeStored_ShowsTheBond_AndClaimsNothing()
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "4");
        _api.LosesAnswers = true;
        await Enter(Percent(page));

        AssertReadAgain(page);
        Assert.EndsWith("4.00%", Row(page, 2).TextContent.Trim());
    }

    [Fact]
    public async Task RequestLost_SaysWhatIsStored_AndKeepsTheInput()
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "4");
        _api.LosesRequests = true;
        await Enter(Percent(page));

        Assert.Equal(_notStored, Message(page));
        Assert.Equal("4", Percent(page).GetAttribute("value"));
        Assert.EndsWith("3.80%", Row(page, 2).TextContent.Trim());
    }

    [Fact]
    public async Task NothingKnown_ClaimsNothing_UntilItCanBeChecked()
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "4");
        (_api.LosesAnswers, _api.FailsReads) = (true, true);
        await Enter(Percent(page));

        Assert.StartsWith(_notConfirmed, Message(page));
        Assert.All(page.FindAll(".fm-bond fieldset"), fields => Assert.True(fields.HasAttribute("disabled")));

        _api.FailsReads = false;
        await page.InvokeAsync(_messages.PressAsync);
        AssertReadAgain(page);
        Assert.Single(_api.Changes);
    }

    [Theory]
    [InlineData("2027-02-28")]
    [InlineData("soon")]
    public async Task LegacyRateCanBeUndoneBeforeItReachesTheServer(string lastDay)
    {
        Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = lastDay, Rate = 0.01m });
        var page = Render("?bond=2");
        await Spot(page, "rate-24").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());

        Assert.Equal("Undo", _messages.Current?.ActionName);
        Assert.Empty(_api.Changes);
        await page.InvokeAsync(_messages.PressAsync);
        Assert.NotNull(Spot(page, "rate-24"));
        Assert.Empty(_api.Changes);
    }

    [Theory]
    [InlineData("rate")]
    [InlineData("details")]
    [InlineData("bond")]
    public async Task ChangeAfterTwoHeldRateDeletes_IsBasedOnTheirResult(string change)
    {
        var page = await RemoveTwoLegacyRates();

        if (change == "rate")
        {
            await EditRate(page, 22, "4");
            await Enter(Percent(page));
            Assert.Equal(0.04m, StoredRate(22).Rate);
        }
        else if (change == "details")
        {
            await Spot(page, "details").ClickAsync(new());
            Spot(page, "value").Input("130");
            await Button(page, "Save").ClickAsync(new());
            Assert.Equal(130, Stored(2).UnitValue);
        }
        else
        {
            await Delete(page);
            Assert.DoesNotContain(_api.Bonds, bond => bond.Id == 2);
            return;
        }

        Assert.Equal("Saved.", Message(page));
        Assert.Equal([21, 22, 23], Stored(2).CalculationMethods.Select(rate => rate.Id));
    }

    [Fact]
    public async Task ChangedElsewhere_AfterAHeldRateDelete_IsStillRefused()
    {
        var page = await RemoveTwoLegacyRates();
        Stored(2).Issuer = "Elm Works";

        await EditRate(page, 22, "4");
        await Enter(Percent(page));

        Assert.Contains("Rate was not deleted. This bond was changed in the meantime.", Message(page));
        Assert.Equal(0.038m, StoredRate(22).Rate);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HeldRateDelete_ChangedElsewhere_ShowsTheBond_AndCanBeTriedAgain(bool isCardClosed, bool isReopened)
    {
        Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = "soon", Rate = 0.01m });
        var page = Render("?bond=2");
        await Spot(page, "rate-24").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());
        Stored(2).Name = "Larch 39";
        if (isCardClosed) await Row(page, 1).ClickAsync(new());
        if (isReopened)
        {
            page.WaitForAssertion(() => Assert.Equal("Reed 26", Title(page)));
            await Row(page, 2).ClickAsync(new());
            page.WaitForAssertion(() => Assert.Equal("Larch 38", Title(page)));
        }

        await page.InvokeAsync(() => _messages.SendDeletesAsync());

        Assert.Contains("This bond was changed in the meantime.", Message(page));
        if (!isCardClosed || isReopened) page.WaitForAssertion(() => Assert.Equal("Larch 39", Title(page)));
        Assert.Contains("Larch 39", Names(page));
        Assert.Contains(Stored(2).CalculationMethods, rate => rate.Id == 24);

        await page.InvokeAsync(_messages.PressAsync);
        Assert.DoesNotContain(Stored(2).CalculationMethods, rate => rate.Id == 24);
        Assert.Equal("Larch 39", Stored(2).Name);
    }

    [Fact]
    public async Task HeldRateDelete_Refused_KeepsTheInputForARateThatIsGone()
    {
        Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = "soon", Rate = 0.01m });
        var page = Render("?bond=2");
        await Spot(page, "rate-24").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());
        await EditRate(page, 22, "4");
        Stored(2).CalculationMethods.RemoveAll(rate => rate.Id == 22);

        await page.InvokeAsync(() => _messages.SendDeletesAsync());

        Assert.Contains("This bond was changed in the meantime.", Message(page));
        Assert.Equal("4", Percent(page).GetAttribute("value"));

        // Somebody removed the rate on purpose, so it does not come back without a word.
        await Button(page, "Save").ClickAsync(new());
        Assert.Equal("Not saved. This rate was removed in the meantime. Save to add it again.", Message(page));

        await Button(page, "Save").ClickAsync(new());
        Assert.Equal("Saved.", Message(page));
        Assert.Contains(Stored(2).CalculationMethods, rate => rate is { Rate: 0.04m, DateValue: "2027-02-28" });
    }

    [Theory]
    [InlineData("rate", true)]
    [InlineData("rate", false)]
    [InlineData("details", true)]
    [InlineData("details", false)]
    public async Task HeldRateDelete_ThenTheTypedFieldChangedElsewhere_RefusesTheSaveOnce(string input, bool isDeleted)
    {
        Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = "soon", Rate = 0.01m });
        var page = Render("?bond=2");
        await Spot(page, "rate-24").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());
        if (input == "rate") await EditRate(page, 22, "4");
        else
        {
            await Spot(page, "details").ClickAsync(new());
            Spot(page, "value").Input("130");
        }

        // Before the delete it is refused; right after it, only the card reads the change.
        if (isDeleted) _api.BeforeNextRead = ChangeElsewhere;
        else ChangeElsewhere();
        await page.InvokeAsync(() => _messages.SendDeletesAsync());
        Assert.Equal(!isDeleted, Stored(2).CalculationMethods.Any(rate => rate.Id == 24));

        await Button(page, "Save").ClickAsync(new());
        Assert.Equal(_stale, Message(page));
        Assert.Equal((0.02m, 140m), (StoredRate(22).Rate, Stored(2).UnitValue));

        await Button(page, "Save").ClickAsync(new());
        Assert.Equal("Saved.", Message(page));
        Assert.Equal(input == "rate" ? (0.04m, 140m) : (0.02m, 130m), (StoredRate(22).Rate, Stored(2).UnitValue));

        void ChangeElsewhere() => (StoredRate(22).Rate, Stored(2).UnitValue) = (0.02m, 140m);
    }

    [Fact]
    public async Task HeldRateDelete_ThenTheTypedFieldChangedElsewhere_ShowsTheChangeWhenTheInputIsLeft()
    {
        Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = "soon", Rate = 0.01m });
        var page = Render("?bond=2");
        await Spot(page, "rate-24").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());
        await Spot(page, "details").ClickAsync(new());
        Spot(page, "name").Input("Larch 40");
        Stored(2).Name = "Larch 39";
        await page.InvokeAsync(() => _messages.SendDeletesAsync());

        var dialogs = _context.Render<MudDialogProvider>();
        var leaving = Button(page, "Cancel").ClickAsync(new());
        await Answer(dialogs, "Discard");
        await leaving;

        page.WaitForAssertion(() => Assert.Equal("Larch 39", Title(page)));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Conflict, true)]
    public async Task TypedFieldChangedElsewhere_SaveFailsForAnotherReason_KeepsTheNewerBond_AndOffersNoTryAgain(HttpStatusCode status, bool failsReads)
    {
        var page = await TypeOverAChangeElsewhere();
        _api.Refusal = (status, "This bond was changed in the meantime. Check it and try again.");
        _api.FailsReads = failsReads;

        await Button(page, "Save").ClickAsync(new());

        Assert.Equal(_stale, Message(page));
        Assert.Null(_messages.Current?.ActionName);
        Assert.Contains("Larch 39", Names(page));
        Assert.Equal("Larch 39", Title(page));
        Assert.Equal("4", Percent(page).GetAttribute("value"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TypedFieldChangedElsewhere_OpeningAnotherRate_StartsFromTheNewerBond(bool isRateGone)
    {
        var page = await TypeOverAChangeElsewhere(() =>
        {
            if (isRateGone) Stored(2).CalculationMethods.RemoveAll(rate => rate.Id == 23);
            else StoredRate(23).Rate = 0.06m;
        });
        var dialogs = _context.Render<MudDialogProvider>();
        var opening = Spot(page, "rate-23").ClickAsync(new());
        await Answer(dialogs, "Discard");
        await opening;

        page.WaitForAssertion(() => Assert.Equal("Larch 39", Title(page)));
        if (isRateGone)
        {
            Assert.Empty(page.FindAll(".fm-bond-rate input[inputmode]"));
            return;
        }

        Assert.Equal("6", Percent(page).GetAttribute("value"));
        Percent(page).Input("7");
        await Button(page, "Save").ClickAsync(new());
        Assert.Equal("Saved.", Message(page));
    }

    // The card has read the other change while the same rate was being typed.
    private async Task<IRenderedComponent<AdminBonds>> TypeOverAChangeElsewhere(Action? alsoChange = null)
    {
        Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = "soon", Rate = 0.01m });
        var page = Render("?bond=2");
        await Spot(page, "rate-24").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());
        await EditRate(page, 22, "4");
        _api.BeforeNextRead = () =>
        {
            (Stored(2).Name, StoredRate(22).Rate) = ("Larch 39", 0.02m);
            alsoChange?.Invoke();
        };
        await page.InvokeAsync(() => _messages.SendDeletesAsync());
        return page;
    }

    [Fact]
    public async Task HeldRateDelete_ShowsThePeriodsWithoutThatRate()
    {
        Stored(2).CalculationMethods.Insert(0, new() { Id = 5, DateValue = "2027-02-28", Rate = 0.01m });
        var page = Render("?bond=2");
        Assert.Contains("Not used", Spot(page, "rate-22").TextContent);

        await Spot(page, "rate-5").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());

        Assert.DoesNotContain("Not used", Spot(page, "rate-22").TextContent);
        Assert.Contains("Today", Spot(page, "rate-22").TextContent);
    }

    [Fact]
    public async Task HeldBondDelete_ChangedElsewhere_ShowsTheBond_AndCanBeTriedAgain()
    {
        var page = Render("?bond=2");
        await Spot(page, "delete").ClickAsync(new());
        Stored(2).Name = "Larch 39";

        await page.InvokeAsync(() => _messages.SendDeletesAsync());

        Assert.Contains("This bond was changed in the meantime.", Message(page));
        Assert.Contains("Larch 39", Names(page));

        // Changed once more since the user was told, so it is refused once more.
        Stored(2).Name = "Larch 40";
        await page.InvokeAsync(_messages.PressAsync);
        Assert.Contains("Larch 40", Names(page));
        await page.InvokeAsync(_messages.PressAsync);
        Assert.DoesNotContain(_api.Bonds, bond => bond.Id == 2);
    }

    [Fact]
    public async Task HeldRateDelete_FreesItsDate()
    {
        Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = "2027-02-28", Rate = 0.01m });
        var page = Render("?bond=2");
        await Spot(page, "rate-24").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());

        await EditRate(page, 22, "4");
        await Enter(Percent(page));

        Assert.Equal("Saved.", Message(page));
        Assert.Equal((0.04m, 3), (StoredRate(22).Rate, Stored(2).CalculationMethods.Count));
    }

    [Theory]
    [InlineData("rate-22")]
    [InlineData("details")]
    public async Task NothingKnown_CanBeCheckedOnTheCard_WhenTheMessageIsClosed(string spot)
    {
        var page = Render("?bond=2");
        await Spot(page, spot).ClickAsync(new());
        if (spot == "details") Spot(page, "value").Input("130");
        else Percent(page).Input("4");
        (_api.LosesAnswers, _api.FailsReads) = (true, true);
        await Button(page, "Save").ClickAsync(new());
        await page.InvokeAsync(() => _messages.Close(_messages.Current!));

        _api.FailsReads = false;
        await Button(page, "Check again").ClickAsync(new());

        AssertReadAgain(page);
        Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent == "Check again");
    }

    [Fact]
    public async Task Add_CurrenciesNotLoaded_SaysSoAtTheField_AndTriesAgain()
    {
        var page = Render();
        _api.FailsReads = true;
        await Spot(page, "add").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Contains("Couldn’t load currencies", page.Find(".fm-bond [role=alert]").TextContent));
        Assert.Null(_messages.Current);

        _api.FailsReads = false;
        await Button(page, "Try again").ClickAsync(new());

        Assert.Equal(2, page.FindAll("[data-spot=currency] option").Count);
        Assert.Empty(page.FindAll(".fm-bond [role=alert]"));
    }

    [Fact]
    public async Task OldRate_WithADateWrittenDifferently_ReturnsInTheFormOfTheApi()
    {
        Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = "2029/02/28", Rate = 0.01m });
        var page = Render("?bond=2");
        await Spot(page, "rate-24").ClickAsync(new());
        await Button(page, "Remove").ClickAsync(new());
        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal("2029-02-28", Stored(2).CalculationMethods[^1].DateValue);
    }

    [Fact]
    public async Task WhileSaving_NothingElseHappens()
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "4");
        _api.Held = new();
        var saving = Enter(Percent(page));
        Assert.True(page.FindComponent<BondCard>().Instance.IsBusy);

        await Row(page, 3).ClickAsync(new());
        await page.InvokeAsync(page.Instance.OnEscapeAsync);
        Assert.EndsWith("?bond=2", Navigation.Uri);

        _api.Held.SetResult();
        await saving;
        page.WaitForAssertion(() => Assert.Equal("Saved.", Message(page)));
        Assert.Single(_api.Changes);
    }

    // ---- Unsaved input

    [Fact]
    public async Task Unsaved_AsksBeforeItIsDiscarded()
    {
        var page = Render("?bond=2");
        var dialogs = _context.Render<MudDialogProvider>();
        await EditRate(page, 22, "4");

        var leaving = Row(page, 3).ClickAsync(new());
        await Answer(dialogs, "Keep editing");
        await leaving;
        await Until(() => Visits.FirstOrDefault()?.State == NavigationState.Prevented);
        Assert.EndsWith("?bond=2", Navigation.Uri);
        Assert.Equal("4", Percent(page).GetAttribute("value"));

        leaving = Row(page, 3).ClickAsync(new());
        await Answer(dialogs, "Discard");
        await leaving;
        // bUnit does not show the next bond after an answer that took a while; the browser does.
        await Until(() => Visits.FirstOrDefault() is { Uri: "Admin/Bonds?bond=3", State: NavigationState.Succeeded });
        Assert.Empty(_api.Changes);
    }

    [Fact]
    public async Task Unsaved_EscapePressedTwice_AsksOnce()
    {
        var page = Render("?bond=2");
        var dialogs = _context.Render<MudDialogProvider>();
        await EditRate(page, 22, "4");

        var first = page.InvokeAsync(page.Instance.OnEscapeAsync);
        await page.InvokeAsync(page.Instance.OnEscapeAsync);
        await Answer(dialogs, "Discard");
        await first;

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".fm-bond-editor")));
        Assert.Empty(dialogs.FindAll(".mud-dialog"));
    }

    [Fact]
    public async Task Unsaved_DiscardedForAStepThatWasReplaced_AsksAgain()
    {
        var page = Render("?bond=2");
        var dialogs = _context.Render<MudDialogProvider>();
        await EditRate(page, 22, "4");

        await page.InvokeAsync(() => Navigation.NavigateTo("Admin/Bonds"));
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll(".mud-dialog")));
        await page.InvokeAsync(() => Navigation.NavigateTo("Admin/Bonds"));
        await Answer(dialogs, "Discard");
        Assert.EndsWith("?bond=2", Navigation.Uri);

        // Until the first answer has arrived, Escape does nothing.
        Task closing = Task.CompletedTask;
        await Until(() =>
        {
            if (dialogs.FindAll(".mud-dialog").Count > 0) return true;
            closing = page.InvokeAsync(page.Instance.OnEscapeAsync);
            return false;
        });
        await Answer(dialogs, "Keep editing");
        await closing;
        Assert.Equal("4", Percent(page).GetAttribute("value"));
    }

    [Fact]
    public async Task Unsaved_WarnsBeforeTheTabIsClosed()
    {
        var page = Render("?bond=2");
        bool Warns() => page.FindComponents<NavigationLock>().Any(x => x.Instance.ConfirmExternalNavigation);
        await Spot(page, "rate-22").ClickAsync(new());
        Assert.False(Warns());
        Percent(page).Input("4");
        Assert.True(Warns());
        await Enter(Percent(page));
        Assert.False(Warns());
    }

    [Fact]
    public async Task Untouched_LeavesWithoutAQuestion()
    {
        var page = Render("?bond=2");
        await Spot(page, "rate-22").ClickAsync(new());
        await Row(page, 3).ClickAsync(new());
        page.WaitForAssertion(() => Assert.Contains("Birch 30", Title(page)));
    }

    // ---- Details

    [Fact]
    public async Task Details_AreSavedWithEnter_AndUndone()
    {
        var page = Render("?bond=2");
        await Spot(page, "details").ClickAsync(new());
        Assert.Empty(page.FindAll(".fm-bond [data-spot=currency], .fm-bond [data-spot=start]"));
        Spot(page, "name").Input(" Larch 39 ");
        Spot(page, "value").Input("130,5");
        Assert.Contains("Also changes past values", page.Markup);
        await Enter(Spot(page, "value"));

        Assert.Equal(("Larch 39", 130.5m), (Stored(2).Name, Stored(2).UnitValue));
        Assert.Contains("Larch 39", Row(page, 2).TextContent);

        await page.InvokeAsync(_messages.PressAsync);
        Assert.Equal(("Larch 38", 125m), (Stored(2).Name, Stored(2).UnitValue));
    }

    // ---- Adding

    [Fact]
    public async Task Add_CreatesABondWithAllItsRates()
    {
        var page = await StartAdding();
        FillIn(page, "Hazel 35");
        Percent(page).Input("4");
        await Enter(Percent(page));
        // Enter in a rate adds another one and creates nothing.
        Assert.Empty(_api.Changes);
        page.FindAll(".fm-bond-rate input[inputmode]")[1].Input("5");
        await Button(page, "Create bond").ClickAsync(new());

        Assert.Equal(["2027-07-14", "2028-07-14"], Stored(4).CalculationMethods.Select(rate => rate.DateValue));
        Assert.Equal("Saved.", Message(page));
        Assert.Equal("Hazel 35", Names(page)[0]);
        Assert.EndsWith("?bond=4", Navigation.Uri);
        Assert.Equal("true", Row(page, 4).GetAttribute("aria-expanded"));
    }

    [Fact]
    public async Task Add_WithAnUnusualRate_AsksBeforeTheBondIsCreated()
    {
        var page = await StartAdding();
        var dialogs = _context.Render<MudDialogProvider>();
        FillIn(page, "Hazel 35");
        Percent(page).Input("530");

        var saving = Button(page, "Create bond").ClickAsync(new());
        dialogs.WaitForAssertion(() => Assert.Contains("530.00% a year is unusually high.", dialogs.Markup));
        Assert.Empty(_api.Changes);
        await Answer(dialogs, "Save anyway");
        await saving;

        Assert.Equal(5.3m, Assert.Single(Stored(4).CalculationMethods).Rate);
    }

    [Fact]
    public async Task Add_UndoOfARemovedRate_KeepsWhatWasTypedSince()
    {
        var page = await StartAdding();
        FillIn(page, "Hazel 35");
        Percent(page).Input("4");
        await Button(page, "Add rate").ClickAsync(new());
        await page.Find("[aria-label='Remove rate 1']").ClickAsync(new());
        Assert.Single(page.FindAll(".fm-bond-rate input[inputmode]"));
        Spot(page, "name").Input("Hazel 36");

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal(["4", ""], page.FindAll(".fm-bond-rate input[inputmode]").Select(field => field.GetAttribute("value")));
        Assert.Equal("Hazel 36", Spot(page, "name").GetAttribute("value"));
    }

    [Theory]
    [InlineData(true, "Not confirmed. The list now has “Hazel 35” from Cloudquill, 100.00 PLN. Check whether it is yours before you add it again.")]
    [InlineData(false, "Not confirmed. The list has no new bond with this name, but it may still appear. Check the list before you add it again.")]
    public async Task Add_AnswerLost_ClaimsNothing_AndKeepsTheInput(bool isCreated, string expected)
    {
        var page = await StartAdding();
        FillIn(page, "Hazel 35");
        Percent(page).Input("4");
        (_api.LosesAnswers, _api.LosesRequests) = (isCreated, !isCreated);
        await Button(page, "Create bond").ClickAsync(new());

        Assert.Equal(expected, Message(page));
        Assert.EndsWith("?bond=new", Navigation.Uri);
        Assert.Equal("Hazel 35", Spot(page, "name").GetAttribute("value"));
        // The list is up to date, and adding it again takes a decision.
        Assert.Equal(isCreated, Names(page).Contains("Hazel 35"));
        Assert.True(Button(page, "Create bond").HasAttribute("disabled"));
        Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent is "Undo" or "Try again");
        Assert.Single(_api.Changes);

        (_api.LosesAnswers, _api.LosesRequests) = (false, false);
        if (!isCreated)
        {
            // It arrived late after all.
            Add(4, "Hazel 35", "Cloudquill", (41, "2027-07-14", 4m)).UnitValue = 100;
            await page.InvokeAsync(_messages.PressAsync);
            Assert.Contains("The list now has “Hazel 35”", Message(page));
        }

        await Button(page, "Edit again").ClickAsync(new());
        Spot(page, "name").Input("Hazel 36");
        await Button(page, "Create bond").ClickAsync(new());
        Assert.Equal("Saved.", Message(page));
        Assert.Equal("Hazel 36", Names(page)[0]);
    }

    [Fact]
    public async Task NewRate_AnswerLost_OffersNoUndo()
    {
        var page = Render("?bond=2");
        await Spot(page, "add-rate").ClickAsync(new());
        Percent(page).Input("5");
        _api.LosesAnswers = true;
        await Button(page, "Save").ClickAsync(new());

        AssertReadAgain(page);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removal_AnswerLost_OffersNoUndo(bool isDone)
    {
        var page = Render("?bond=2");
        await Spot(page, "rate-22").ClickAsync(new());
        (_api.LosesAnswers, _api.LosesRequests) = (isDone, !isDone);
        await Button(page, "Remove").ClickAsync(new());

        if (isDone) AssertReadAgain(page);
        else Assert.Equal(_notStored, Message(page));
    }

    [Fact]
    public async Task Deletion_AnswerLost_SaysWhetherTheBondIsStillStored()
    {
        var page = Render("?bond=2");
        _api.LosesRequests = true;
        await Delete(page);
        page.WaitForAssertion(() => Assert.Contains("The server did not confirm the deletion and the bond still exists.", Message(page)));

        // What was asked about is not the bond as it is now, so it is not deleted.
        _api.LosesRequests = false;
        Stored(2).Name = "Larch 39";
        await page.InvokeAsync(_messages.PressAsync);
        page.WaitForAssertion(() => Assert.Contains("This bond was changed in the meantime. Check it and try again.", Message(page)));
        Assert.Contains(_api.Bonds, bond => bond.Id == 2);
    }

    [Fact]
    public async Task RequestThatArrivesAfterReading_MakesTheRepeatedOneHarmless()
    {
        var page = Render("?bond=2");
        await Spot(page, "add-rate").ClickAsync(new());
        Percent(page).Input("5");
        _api.LosesRequests = true;
        _api.AfterNextRead = () => Stored(2).CalculationMethods.Add(new() { Id = 24, DateValue = "2029-02-28", Rate = 0.05m });
        await Button(page, "Save").ClickAsync(new());
        Assert.Equal(_notStored, Message(page));

        _api.LosesRequests = false;
        await page.InvokeAsync(_messages.PressAsync);
        Assert.Equal("This bond was changed in the meantime. This is how it is stored now.", Message(page));
        Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent is "Undo" or "Try again" or "Save");
        Assert.Equal(4, Stored(2).CalculationMethods.Count);
    }

    [Theory]
    [InlineData("details", false)]
    [InlineData("details", true)]
    [InlineData("rate", false)]
    [InlineData("rate", true)]
    [InlineData("removal", false)]
    public async Task AnswerLost_AndChangedElsewhere_SaysSo_AndDoesNotOfferToTryAgain(string change, bool hasArrived)
    {
        var page = Render("?bond=2");
        // With an answer lost and nothing readable, the other change comes before the bond is checked again.
        (_api.LosesAnswers, _api.LosesRequests, _api.FailsReads) = (hasArrived, !hasArrived, true);
        await Spot(page, change == "details" ? "details" : "rate-22").ClickAsync(new());
        if (change == "details") Spot(page, "value").Input("130");
        if (change == "rate") Percent(page).Input("4");
        await Button(page, change == "removal" ? "Remove" : "Save").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Equal(_notConfirmed, Message(page)));
        if (change == "details") Stored(2).UnitValue = 140;
        else StoredRate(22).Rate = 0.09m;
        (_api.LosesAnswers, _api.LosesRequests, _api.FailsReads) = (false, false, false);
        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal("No answer came. This bond was changed in the meantime. Check it and try again.", Message(page));
        Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent is "Undo" or "Try again");
        Assert.Single(_api.Changes);
        if (change == "details") Assert.Equal("130", Spot(page, "value").GetAttribute("value"));
        if (change == "rate") Assert.Equal("4", Percent(page).GetAttribute("value"));
    }

    [Fact]
    public async Task ChangedElsewhere_SavingAgainKeepsTheOtherChange()
    {
        var page = Render("?bond=2");
        await Spot(page, "details").ClickAsync(new());
        Spot(page, "value").Input("130");
        Stored(2).Issuer = "Elm Works";
        await Button(page, "Save").ClickAsync(new());
        Assert.Equal(_stale, Message(page));
        page.WaitForAssertion(() => Assert.Equal("Elm Works", Spot(page, "issuer").GetAttribute("value")));

        await Button(page, "Save").ClickAsync(new());
        Assert.Equal(("Elm Works", 130m), (Stored(2).Issuer, Stored(2).UnitValue));

        await Spot(page, "rate-22").ClickAsync(new());
        LastDay(page).Input("2027-03-31");
        StoredRate(22).Rate = 0.05m;
        await Button(page, "Save").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Equal("5", Percent(page).GetAttribute("value")));
        Assert.Equal("2027-03-31", LastDay(page).GetAttribute("value"));
        Assert.Equal((0.05m, "2027-02-28"), (StoredRate(22).Rate, StoredRate(22).DateValue));
    }

    [Fact]
    public async Task ChangedElsewhere_AndNotReadAgain_IsStillNotOverwritten()
    {
        var page = Render("?bond=2");
        await Spot(page, "details").ClickAsync(new());
        Spot(page, "value").Input("130");
        Stored(2).Issuer = "Elm Works";
        _api.FailsReads = true;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await Button(page, "Save").ClickAsync(new());
            Assert.Equal(_stale, Message(page));
        }

        Assert.Equal(("Elm Works", 125m), (Stored(2).Issuer, Stored(2).UnitValue));
    }

    [Theory]
    [InlineData("details")]
    [InlineData("rate-22")]
    [InlineData("add-rate")]
    [InlineData("Remove")]
    public async Task Undo_AfterAnotherChange_IsRefused(string change)
    {
        var page = Render("?bond=2");
        await Spot(page, change == "Remove" ? "rate-22" : change).ClickAsync(new());
        if (change == "details") Spot(page, "value").Input("130");
        else if (change != "Remove") Percent(page).Input("6");
        await Button(page, change == "Remove" ? "Remove" : "Save").ClickAsync(new());

        Stored(2).UnitValue = 140;
        var rates = Stored(2).CalculationMethods.Select(rate => (rate.Id, rate.Rate)).ToList();
        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal(_stale, Message(page));
        Assert.Equal(140, Stored(2).UnitValue);
        Assert.Equal(rates, Stored(2).CalculationMethods.Select(rate => (rate.Id, rate.Rate)));
        Assert.Contains("140.00 PLN", page.Find(".fm-bond").TextContent);
        AssertNoUndo(page);
    }

    [Fact]
    public async Task ChangedElsewhere_ShowsTheBondAsItIsNow_AndKeepsTheInput()
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "4");
        Stored(2).Name = "Larch 39";
        _api.Refusal = (HttpStatusCode.Conflict, "Another change was made at the same moment. Check the bond and try again.");
        await Enter(Percent(page));

        page.WaitForAssertion(() => Assert.EndsWith("Another change was made at the same moment. Check the bond and try again.", Message(page)));
        Assert.Equal("Larch 39", Title(page));
        Assert.Contains("Larch 39", Names(page));
        Assert.Equal("4", Percent(page).GetAttribute("value"));
    }

    [Fact]
    public async Task Add_Incomplete_SaysWhatIsMissing()
    {
        var page = await StartAdding();
        await Button(page, "Create bond").ClickAsync(new());

        Assert.Equal(["Enter a name.", "Enter an issuer.", "Enter a positive value.", "Enter a positive rate."],
            page.FindAll(".fm-bond .fm-bond-error").Select(error => error.TextContent));
        Assert.Equal("name", LastFocus());
        Assert.Empty(_api.Changes);
    }

    // ---- Deleting

    [Fact]
    public async Task Delete_Confirmed_TakesTheBondOffTheList()
    {
        var page = Render("?bond=2");
        await Delete(page);

        page.WaitForAssertion(() => Assert.Equal(["Birch 30", "Reed 26"], Names(page)));
        Assert.EndsWith("Admin/Bonds", Navigation.Uri);
        Assert.Equal([false, "bond-1"], _page.Invocations["placed"][^1].Arguments);
    }

    [Fact]
    public async Task DeleteCanBeUndoneBeforeItReachesTheServer()
    {
        var page = Render("?bond=2");
        await Spot(page, "delete").ClickAsync(new());
        Assert.Empty(_api.Changes);
        Assert.Equal("Undo", _messages.Current?.ActionName);

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Contains("Larch 38", Names(page));
        Assert.Empty(_api.Changes);
    }

    [Fact]
    public async Task RenamedBond_StaysInTheFilteredList_WhenTheMessageCloses()
    {
        var page = Render("?bond=2");
        Spot(page, "search").Input("Larch");
        await Spot(page, "details").ClickAsync(new());
        Spot(page, "name").Input("Rowan 38");
        await Button(page, "Save").ClickAsync(new());
        Assert.Equal(["Rowan 38"], Names(page));

        await page.InvokeAsync(() => _messages.Close(_messages.Current!));

        Assert.Equal(["Rowan 38"], Names(page));
    }

    [Fact]
    public async Task Link_ToADeletedBond_LeadsToTheList()
    {
        var page = Render("?bond=2");
        await Spot(page, "delete").ClickAsync(new());
        page.WaitForAssertion(() => Assert.EndsWith("Admin/Bonds", Navigation.Uri));

        await page.InvokeAsync(() => Navigation.NavigateTo("Admin/Bonds?bond=2"));

        await Until(() => Navigation.Uri.EndsWith("Admin/Bonds", StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".fm-bonds-panel--open")));
    }

    [Fact]
    public async Task Delete_OfTheOnlyBond_SaysThatThereAreNone()
    {
        _api.Bonds.RemoveAll(bond => bond.Id != 2);
        var page = Render("?bond=2");
        await Spot(page, "delete").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("No bonds yet.", page.Markup));
    }

    [Fact]
    public async Task PendingDeleteSurvivesLeavingThePage()
    {
        var page = Render("?bond=2");
        await Spot(page, "delete").ClickAsync(new());
        await _context.DisposeComponentsAsync();
        _messages.LeavePage();

        Assert.Equal("Undo", _messages.Current?.ActionName);
        Assert.True(await _messages.SendDeletesAsync());
        Assert.DoesNotContain(_api.Bonds, bond => bond.Id == 2);
    }

    [Fact]
    public async Task Delete_OfABondInUse_SaysWhyItIsRefused()
    {
        const string reason = "This bond has transactions, so it can't be deleted.";
        var page = Render("?bond=2");
        _api.Refusal = (HttpStatusCode.Conflict, reason);
        await Delete(page);

        page.WaitForAssertion(() => Assert.Contains(reason, Message(page)));
        Assert.Equal(3, Names(page).Length);
        Assert.Equal("Try again", _messages.Current?.ActionName);
    }

    [Fact]
    public async Task DeletedElsewhere_SaysSo_AndLeavesTheList()
    {
        var page = Render("?bond=2");
        await EditRate(page, 22, "4");
        _api.Bonds.RemoveAll(bond => bond.Id == 2);
        await Enter(Percent(page));

        Assert.Equal("This bond no longer exists.", Message(page));
        Assert.Equal(["Birch 30", "Reed 26"], Names(page));
        Assert.Single(page.FindAll(".fm-bonds-panel--open"));

        // What was typed is still there, so it is not thrown away without a question.
        var dialogs = _context.Render<MudDialogProvider>();
        var closing = page.InvokeAsync(page.Instance.OnEscapeAsync);
        await Answer(dialogs, "Keep editing");
        await closing;
        Assert.Equal("4", Percent(page).GetAttribute("value"));
    }

    // ---- Helpers

    private void AssertReadAgain(IRenderedComponent<AdminBonds> page)
    {
        Assert.Equal(_readAgain, Message(page));
        Assert.Empty(page.FindAll(".fm-bond-editor"));
        AssertNoUndo(page);
    }

    private void AssertNoUndo(IRenderedComponent<AdminBonds> page) => Assert.NotEqual("Undo", _messages.Current?.ActionName);

    private BondDetails Add(int id, string name, string issuer, params (int Id, string LastDay, decimal Percent)[] rates)
    {
        BondDetails bond = new(name, issuer, new(2025, 3, 1), new(2025, 3, 31),
            [.. rates.Select(rate => new BondCalculationMethod { Id = rate.Id, DateValue = rate.LastDay, Rate = rate.Percent / 100 })], unitValue: 125)
        { Id = id };
        _api.Bonds.Add(bond);
        return bond;
    }

    private BondDetails Stored(int id) => _api.Bonds.Single(bond => bond.Id == id);
    private BondCalculationMethod StoredRate(int id) => _api.Bonds.SelectMany(bond => bond.CalculationMethods).Single(rate => rate.Id == id);

    private IRenderedComponent<AdminBonds> Render(string query = "")
    {
        Navigation.NavigateTo("Admin/Bonds" + query);
        var page = _context.Render<AdminBonds>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("button.fm-bonds-row")));
        return page;
    }

    private async Task<IRenderedComponent<AdminBonds>> StartAdding()
    {
        var page = Render();
        await Spot(page, "add").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("[data-spot=currency] option").Count));
        return page;
    }

    // The first is sent when the second is removed, which is still held afterwards.
    private async Task<IRenderedComponent<AdminBonds>> RemoveTwoLegacyRates()
    {
        Stored(2).CalculationMethods.AddRange([new() { Id = 24, DateValue = "soon", Rate = 0.01m }, new() { Id = 25, DateValue = "later", Rate = 0.02m }]);
        var page = Render("?bond=2");
        foreach (var id in new[] { 24, 25 })
        {
            await Spot(page, $"rate-{id}").ClickAsync(new());
            await Button(page, "Remove").ClickAsync(new());
        }

        Assert.Equal("Undo", _messages.Current?.ActionName);
        await Until(() => Stored(2).CalculationMethods.Count == 4);
        return page;
    }

    private static void FillIn(IRenderedComponent<AdminBonds> page, string name)
    {
        Spot(page, "name").Input(name);
        Spot(page, "issuer").Input("Cloudquill");
        Spot(page, "value").Input("100");
    }

    private static async Task EditRate(IRenderedComponent<AdminBonds> page, int id, string percent)
    {
        await Spot(page, $"rate-{id}").ClickAsync(new());
        Percent(page).Input(percent);
    }

    private async Task Delete(IRenderedComponent<AdminBonds> page)
    {
        await Spot(page, "delete").ClickAsync(new());
        await page.InvokeAsync(() => _messages.SendDeletesAsync());
    }

    // bUnit finishes a navigation in the background, draws nothing for it, and has no entry for it until then.
    private static async Task Until(Func<bool> isSo)
    {
        for (var attempt = 0; attempt < 500 && !isSo(); attempt++) await Task.Delay(10, Xunit.TestContext.Current.CancellationToken);
        Assert.True(isSo());
    }

    private static async Task Answer(IRenderedComponent<MudDialogProvider> dialogs, string answer)
    {
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll(".mud-dialog")));
        await dialogs.FindAll("button").Single(button => button.TextContent.Trim() == answer).ClickAsync(new());
    }

    private static string[] Names(IRenderedComponent<AdminBonds> page) =>
        [.. page.FindAll("button.fm-bonds-row .fm-bonds-name > span:first-child").Select(name => name.TextContent)];

    private static string[] Periods(IRenderedComponent<AdminBonds> page) =>
        [.. page.FindAll(".fm-bond-period > span").Select(period => period.TextContent.Replace("Edit rate, ", null).Replace("Today", null).Trim())];

    private static IElement Row(IRenderedComponent<AdminBonds> page, int id) => page.Find($"button.fm-bonds-row[data-spot=bond-{id}]");
    private static IElement Spot(IRenderedComponent<AdminBonds> page, string spot) => page.Find($"[data-spot={spot}]");
    private static IElement Percent(IRenderedComponent<AdminBonds> page) => page.Find(".fm-bond-rate input[inputmode]");
    private static IElement LastDay(IRenderedComponent<AdminBonds> page) => page.Find(".fm-bond-rate input[type=date]");
    private static IElement Button(IRenderedComponent<AdminBonds> page, string text) => page.FindAll("button").Single(button => button.TextContent.Trim() == text);
    private static Task Enter(IElement field) => field.KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });
    private static string Title(IRenderedComponent<AdminBonds> page) => page.Find(".fm-bond h2").TextContent;
    private string Message(IRenderedComponent<AdminBonds> page) => _messages.Current?.Text ?? string.Empty;
    private object? LastFocus() => _page.Invocations["focus"][^1].Arguments[0];
}