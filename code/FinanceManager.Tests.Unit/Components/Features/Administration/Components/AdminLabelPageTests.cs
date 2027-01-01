using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.Components.Labels;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Web;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public sealed class AdminLabelPageTests
{
    private const string _refusal = "Invented reason for the refusal.";
    private const string _failure = "The server could not do it.";
    private readonly Mock<ILoginService> _login = new();
    private readonly Server _server = new();
    private readonly Dictionary<string, string> _controlNames = [];
    private StatusMessages _messages = default!;

    [Fact]
    public async Task List_ShowsEveryLabelByName_WithItsSpendingType()
    {
        _server.Add("Rent", "Essential").Add("books").Add("Art", "Unknown");
        await using var context = Context();
        var page = Loaded(context);

        Assert.Equal(["Art", "books", "Rent"], Names(page));
        Assert.Equal(["Unknown", "", "Essential"], page.FindAll("select").Select(select => select.GetAttribute("value")));
        Assert.Contains("(label 1)", page.Find("[aria-label='Rename Rent']").GetAttribute("title"));
    }

    [Fact]
    public async Task Load_Failed_CanBeTriedAgain()
    {
        _server.Add("Rent");
        _server.Statuses["get-count"] = HttpStatusCode.InternalServerError;
        await using var context = Context();
        var page = context.Render<AdminLabelPage>();
        page.WaitForAssertion(() => Assert.Contains("Couldn’t load the labels.", page.Markup));
        Assert.DoesNotContain("No labels yet", page.Markup);

        _server.Statuses.Clear();
        await ClickTextAsync(page, "Try again");

        page.WaitForAssertion(() => Assert.Equal(["Rent"], Names(page)));
    }

    [Fact]
    public async Task NoLabels_OpensTheFieldForTheFirst()
    {
        await using var context = Context();
        var page = context.Render<AdminLabelPage>();

        page.WaitForAssertion(() => Assert.Contains("No labels yet.", page.Markup));
        Assert.NotNull(page.Find("[aria-label='Name of the new label']"));
    }

    [Fact]
    public async Task Search_NarrowsTheList_AndCanBeCleared()
    {
        _server.Add("Rent").Add("Books");
        await using var context = Context();
        var page = Loaded(context);

        await page.InvokeAsync(() => page.Find("[type=search]").InputAsync(new ChangeEventArgs { Value = "BOO" }));
        Assert.Equal(["Books"], Names(page));

        await page.InvokeAsync(() => page.Find("[type=search]").InputAsync(new ChangeEventArgs { Value = "zzz" }));
        Assert.Contains("No labels match “zzz”.", page.Markup);

        await ClickTextAsync(page, "Clear the search");
        Assert.Equal(["Books", "Rent"], Names(page));
    }

    [Fact]
    public async Task Pages_AppearOnlyForALongList_AndSearchLeadsToTheFirst()
    {
        for (var number = 1; number <= 20; number++) _server.Add($"Label {number:00}");
        await using (var context = Context()) Assert.Empty(Loaded(context).FindAll("nav"));

        _server.Add("Label 21");
        await using var longer = Context();
        var page = Loaded(longer);
        Assert.Equal(20, Names(page).Count);

        await ClickTextAsync(page, "Next");
        Assert.Equal(["Label 21"], Names(page));
        Assert.Contains("Page 2 of 2", page.Markup);
        await ClickTextAsync(page, "Previous");
        Assert.Contains("Label 01", Names(page));

        await ClickTextAsync(page, "Next");
        await page.InvokeAsync(() => page.Find("[type=search]").InputAsync(new ChangeEventArgs { Value = "Label 0" }));
        Assert.Equal(9, Names(page).Count);
    }

    [Fact]
    public async Task Rename_SavesTheTrimmedName_KeepsThePlace_AndCanBeUndone()
    {
        _server.Add("Books").Add("Rent");
        await using var context = Context();
        var page = Loaded(context);

        await RenameAsync(page, "Books", "  Zoo ");

        Assert.Equal(["Zoo", "Rent"], Names(page));
        Assert.Equal("Books is now Zoo.", _messages.Current?.Text);
        Assert.Empty(page.FindAll("[aria-label^='New name']"));

        await page.InvokeAsync(_messages.PressAsync);
        Assert.Equal(["Books", "Rent"], Names(page));
        Assert.Equal(["Zoo", "Books"], _server.Sent("update-name"));
    }

    [Fact]
    public async Task Rename_InASearch_KeepsTheRow()
    {
        _server.Add("Books").Add("Rent");
        await using var context = Context();
        var page = Loaded(context);
        await page.InvokeAsync(() => page.Find("[type=search]").InputAsync(new ChangeEventArgs { Value = "boo" }));

        await RenameAsync(page, "Books", "Zoo");

        Assert.Equal(["Zoo"], Names(page));
    }

    [Theory]
    [InlineData("Books")]
    [InlineData(" Books ")]
    public async Task Rename_WithoutAChange_SendsNothing(string typed)
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);

        await RenameAsync(page, "Books", typed);

        Assert.Empty(_server.Sent("update-name"));
        Assert.Empty(page.FindAll("[aria-label^='New name']"));
    }

    [Fact]
    public async Task Rename_ToNothing_AsksForAName()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);

        await RenameAsync(page, "Books", "  ");

        Assert.Equal("Enter a name.", page.Find("form [role=alert]").TextContent);
        Assert.Empty(_server.Sent("update-name"));
    }

    [Fact]
    public async Task Rename_Refused_ShowsTheReasonAndKeepsTheText()
    {
        _server.Add("Books");
        _server.Statuses["update-name"] = HttpStatusCode.Conflict;
        await using var context = Context();
        var page = Loaded(context);

        await RenameAsync(page, "Books", "Rent");

        Assert.Equal(_refusal, page.Find("form [role=alert]").TextContent);
        Assert.Equal("Rent", page.Find("[aria-label='New name for Books']").GetAttribute("value"));
        Assert.Null(_messages.Current);

        await page.InvokeAsync(() => page.Find("[aria-label='New name for Books']").InputAsync(new ChangeEventArgs { Value = "Rents" }));
        Assert.Empty(page.Find("form [role=alert]").TextContent);
    }

    [Fact]
    public async Task Rename_Failed_KeepsTheText_AndTryAgainSavesIt()
    {
        _server.Add("Books");
        _server.Statuses["update-name"] = HttpStatusCode.InternalServerError;
        await using var context = Context();
        var page = Loaded(context);

        await RenameAsync(page, "Books", "Novels");

        Assert.Equal($"Books was not renamed. {_failure}", _messages.Current?.Text);
        Assert.Equal("Novels", page.Find("[aria-label='New name for Books']").GetAttribute("value"));

        _server.Statuses.Clear();
        await page.InvokeAsync(_messages.PressAsync);
        Assert.Equal(["Novels"], Names(page));
    }

    [Fact]
    public async Task Rename_OfALabelThatIsGone_IsNotToldAsDone()
    {
        _server.Add("Books");
        _server.RenameAnswer = false;
        await using var context = Context();
        var page = Loaded(context);

        await RenameAsync(page, "Books", "Novels");

        Assert.Equal(StatusMessageKind.Problem, _messages.Current?.Kind);
    }

    [Fact]
    public async Task Escape_GivesUpTheEdit()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await OpenAsync(page, "Books", "Novels");

        await page.InvokeAsync(() => page.Find("form.fm-label").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));

        Assert.Equal(["Books"], Names(page));
        Assert.Empty(_server.Sent("update-name"));
    }

    [Fact]
    public async Task OpeningAnotherName_KeepsTypedText_AndClosesAnUnchangedField()
    {
        _server.Add("Art").Add("Books").Add("Rent");
        await using var context = Context();
        var page = Loaded(context);
        await OpenAsync(page, "Art", "Drawing");
        await ClickAsync(page, "Rename Books");

        await ClickAsync(page, "Rename Rent");

        Assert.Equal(["Drawing", "Rent"], page.FindAll("[aria-label^='New name']").Select(input => input.GetAttribute("value")));
    }

    [Fact]
    public async Task Rename_WhileSaving_CannotBeSentTwice()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await OpenAsync(page, "Books", "Novels");
        _server.Hold();

        var save = page.InvokeAsync(() => page.Find("form.fm-label").SubmitAsync());
        page.WaitForAssertion(() => Assert.Contains("Saving…", page.Markup));
        await page.InvokeAsync(() => page.Find("form.fm-label").SubmitAsync());
        Assert.True(page.Find("[aria-label='New name for Books']").HasAttribute("readonly"));

        _server.Release();
        await save;
        Assert.Single(_server.Sent("update-name"));
        Assert.Equal(["Novels"], Names(page));
    }

    [Fact]
    public async Task Spending_IsSaved_AndCanBeUndone()
    {
        _server.Add("Books", "Want");
        await using var context = Context();
        var page = Loaded(context);

        await SpendAsync(page, "Books", "Essential");
        Assert.Equal("Books is now Essential.", _messages.Current?.Text);

        await page.InvokeAsync(_messages.PressAsync);
        Assert.Equal(["Essential", "Want"], _server.Sent("add-classification"));
        Assert.Equal("Want", Spending(page, "Books"));
    }

    [Fact]
    public async Task Spending_SetForTheFirstTime_HasNoUndo()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);

        await SpendAsync(page, "Books", "Want");

        Assert.Equal("Books is now Want.", _messages.Current?.Text);
        Assert.Null(_messages.Current?.Action);
    }

    [Fact]
    public async Task Spending_Failed_GoesBack_AndTryAgainSavesIt()
    {
        _server.Add("Books", "Want");
        _server.Statuses["add-classification"] = HttpStatusCode.InternalServerError;
        await using var context = Context();
        var page = Loaded(context);

        await SpendAsync(page, "Books", "Essential");
        Assert.Equal("Want", Spending(page, "Books"));
        Assert.Equal($"Books was not changed to Essential. {_failure}", _messages.Current?.Text);

        _server.Statuses.Clear();
        await page.InvokeAsync(_messages.PressAsync);
        Assert.Equal("Essential", Spending(page, "Books"));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Spending_TwoQuickChanges_AreSentInOrder_AndTheLastWins(HttpStatusCode first)
    {
        _server.Add("Books", "Essential");
        await using var context = Context();
        var page = Loaded(context);
        _server.Hold(first);

        var change = SpendAsync(page, "Books", "Want");
        await SpendAsync(page, "Books", "Investment");
        Assert.Equal(["Want"], _server.Sent("add-classification"));
        _server.Release();
        await change;

        Assert.Equal(["Want", "Investment"], _server.Sent("add-classification"));
        Assert.Equal("Investment", Spending(page, "Books"));
        Assert.Equal("Books is now Investment.", _messages.Current?.Text);
    }

    [Fact]
    public async Task RenameAndSpending_AtTheSameTime_BothStay()
    {
        _server.Add("Books", "Want");
        await using var context = Context();
        var page = Loaded(context);
        await OpenAsync(page, "Books", "Novels");
        _server.Hold();

        var rename = page.InvokeAsync(() => page.Find("form.fm-label").SubmitAsync());
        var change = SpendAsync(page, "Books", "Essential");
        _server.Release();
        await Task.WhenAll(rename, change);

        Assert.Equal(["Novels"], Names(page));
        Assert.Equal("Essential", Spending(page, "Novels"));
    }

    [Fact]
    public async Task Salary_SaysWhyItIsKept_AndOnlyItsSpendingTypeCanChange()
    {
        _server.Add("Salary");
        await using var context = Context();
        var page = Loaded(context);
        Assert.Contains("Always kept", page.Markup);
        Assert.Empty(page.FindAll("[aria-label='Rename Salary'], [aria-label='Remove Salary']"));

        await ClickAsync(page, "Why Salary is always kept");
        Assert.Equal("Salary must stay: What you keep, Investment rate and Investment paycheck look for this name.", _messages.Current?.Text);

        await SpendAsync(page, "Salary", "Want");
        Assert.Equal(["Want"], _server.Sent("add-classification"));
    }

    [Fact]
    public async Task DuplicateSalaryLabels_CanBeCleanedUp()
    {
        _server.Add("Salary").Add("salary");
        await using var context = Context();

        Assert.Equal(2, Loaded(context).FindAll("[title=Remove]").Count);
    }

    [Fact]
    public async Task Add_ShowsTheNewLabel_AndLeadsBackToTheSearch()
    {
        _server.Add("Books").Add("Rent");
        await using var context = Context();
        var page = Loaded(context);
        await ClickTextAsync(page, "Add label");

        await AddAsync(page, " Cycling ");

        Assert.Equal(["Cycling"], _server.Sent("add"));
        Assert.Equal("Cycling added.", _messages.Current?.Text);
        Assert.Equal(["Books", "Cycling", "Rent"], Names(page));
        Assert.Equal("Cycling", page.Find(".fm-label--added .fm-label-rename").TextContent.Trim());
        Assert.NotNull(page.Find("[type=search]"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, _refusal)]
    [InlineData(HttpStatusCode.InternalServerError, "It was not added. Try again.")]
    public async Task Add_NotSaved_SaysWhyAndKeepsTheText(HttpStatusCode status, string expected)
    {
        _server.Add("Books");
        _server.Statuses["add"] = status;
        await using var context = Context();
        var page = Loaded(context);
        await ClickTextAsync(page, "Add label");

        await AddAsync(page, "Cycling");

        Assert.Equal(expected, page.Find("#new-label-problem").TextContent);
        Assert.Equal("Cycling", page.Find("[aria-label='Name of the new label']").GetAttribute("value"));
    }

    [Fact]
    public async Task Add_WithoutAName_SendsNothing_AndEscapeClosesTheField()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await ClickTextAsync(page, "Add label");

        await AddAsync(page, " ");
        Assert.Equal("Enter a name.", page.Find("#new-label-problem").TextContent);
        Assert.Empty(_server.Sent("add"));

        await page.InvokeAsync(() => page.Find("form.fm-labels-tools").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));
        Assert.NotNull(page.Find("[type=search]"));
    }

    [Fact]
    public async Task Add_WhenTheListCannotBeRefreshed_SaysSo_AndTryAgainShowsTheLabel()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await ClickTextAsync(page, "Add label");
        _server.Statuses["get-count"] = HttpStatusCode.InternalServerError;

        await AddAsync(page, "Cycling");
        Assert.Equal("Cycling was added, but the list could not be refreshed.", _messages.Current?.Text);

        _server.Statuses.Clear();
        await page.InvokeAsync(_messages.PressAsync);
        Assert.Equal(["Books", "Cycling"], Names(page));
        Assert.Single(_server.Sent("add"));
    }

    [Fact]
    public async Task Remove_AsksFirst_AndSaysThatAllUsersAreAffected()
    {
        _server.Add("Books");
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);
        var question = await AskToRemoveAsync(page, dialogs, "Books");

        Assert.Contains("\"Books\" is removed from all users' transactions. The transactions themselves stay. This cannot be undone.",
            dialogs.Find(".mud-dialog").TextContent);
        await DialogButtonAsync(dialogs, "Cancel");
        await question;

        Assert.Empty(_server.Sent("delete"));
        Assert.Null(_messages.Current);
        Assert.Equal(["Books"], Names(page));
    }

    [Fact]
    public async Task Remove_BySecondHalfOfADoubleClick_DoesNotAsk()
    {
        _server.Add("Books");
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);

        await page.InvokeAsync(() => page.Find("[aria-label='Remove Books']").ClickAsync(new MouseEventArgs { Detail = 2 }));

        Assert.Empty(dialogs.FindAll(".mud-dialog"));
    }

    [Fact]
    public async Task Remove_Confirmed_IsSentAtOnceWithoutUndo()
    {
        _server.Add("Books").Add("Rent");
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);

        await RemoveAsync(page, dialogs, "Books");

        Assert.Equal(["Rent"], Names(page));
        Assert.Equal(["1"], _server.Sent("delete"));
        Assert.Equal((StatusMessageKind.Done, "Books removed."), (_messages.Current!.Kind, _messages.Current.Text));
        Assert.Null(_messages.Current.Action);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, _failure)]
    [InlineData(HttpStatusCode.Conflict, _refusal)]
    public async Task Remove_Failed_KeepsTheLabel_AndTryAgainSendsItWithoutAsking(HttpStatusCode status, string reason)
    {
        _server.Add("Books");
        _server.Statuses["delete"] = status;
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);

        await RemoveAsync(page, dialogs, "Books");
        Assert.Equal($"Books was not removed. {reason}", _messages.Current?.Text);
        Assert.Equal(["Books"], Names(page));

        _server.Statuses.Clear();
        await page.InvokeAsync(_messages.PressAsync);
        Assert.Contains("No labels yet.", page.Markup);
        Assert.Equal("Books removed.", _messages.Current?.Text);
    }

    [Theory]
    [InlineData(false, "Books was not renamed. " + _failure)]
    [InlineData(true, null)]
    public async Task RenameFailure_AfterLeaving_IsToldOnlyToWhoIsStillSignedIn(bool signsOut, string? expected)
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await OpenAsync(page, "Books", "Novels");
        _server.Hold(HttpStatusCode.InternalServerError);
        var save = page.InvokeAsync(() => page.Find("form.fm-label").SubmitAsync());

        await LeaveAsync(context, signsOut);
        _server.Release();
        await save;

        Assert.Equal(expected, _messages.Current?.Text);
        Assert.Null(_messages.Current?.Action);
        _login.VerifyRemove(login => login.LogginStateChanged -= It.IsAny<Action<bool>>());
    }

    [Theory]
    [InlineData(false, "Books removed.")]
    [InlineData(true, null)]
    public async Task Removal_AfterLeaving_IsToldOnlyToWhoIsStillSignedIn(bool signsOut, string? expected)
    {
        _server.Add("Books");
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);
        var question = await AskToRemoveAsync(page, dialogs, "Books");
        _server.Hold();
        await DialogButtonAsync(dialogs, "Remove");
        page.WaitForAssertion(() => Assert.Contains("Removing…", page.Markup));

        await LeaveAsync(context, signsOut);
        _server.Release();
        await question;

        Assert.Equal(expected, _messages.Current?.Text);
    }

    [Fact]
    public async Task Rename_AfterLeaving_OffersNoUndoForAPageThatIsGone()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await OpenAsync(page, "Books", "Novels");
        _server.Hold();
        var save = page.InvokeAsync(() => page.Find("form.fm-label").SubmitAsync());

        await LeaveAsync(context, signsOut: false);
        _server.Release();
        await save;

        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task Suggestions_CanBeAddedAndDismissed()
    {
        _server.Add("Books");
        _server.Suggestions = [new("Cycling", "Invented rationale", ["Wheel repair"]), new("Pets", "Invented rationale", [])];
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);

        await ClickAsync(page, "Suggest labels");
        dialogs.WaitForAssertion(() => Assert.Contains("Wheel repair", dialogs.Markup));
        await ClickAsync(dialogs, "Add Cycling");
        Assert.Equal("Cycling added.", _messages.Current?.Text);
        Assert.Equal(["Books", "Cycling"], Names(page));

        await ClickAsync(dialogs, "Dismiss Pets");
        Assert.Contains("No new suggestions.", dialogs.Markup);
        Assert.Equal(["Cycling"], _server.Sent("add"));
    }

    [Fact]
    public async Task Suggestion_Refused_ShowsTheReasonAndStays()
    {
        _server.Add("Books");
        _server.Suggestions = [new("Cycling", "Invented rationale", [])];
        _server.Statuses["add"] = HttpStatusCode.Conflict;
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);
        await ClickAsync(page, "Suggest labels");
        dialogs.WaitForAssertion(() => Assert.Contains("Cycling", dialogs.Markup));

        await ClickAsync(dialogs, "Add Cycling");

        Assert.Equal($"Cycling was not added. {_refusal}", _messages.Current?.Text);
        Assert.False(dialogs.Find("[aria-label='Add Cycling']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task Suggestions_Failed_CanBeTriedAgain()
    {
        _server.Add("Books");
        _server.Statuses["suggestions"] = HttpStatusCode.InternalServerError;
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        await ClickAsync(Loaded(context), "Suggest labels");
        dialogs.WaitForAssertion(() => Assert.Contains("Couldn’t get suggestions.", dialogs.Markup));

        _server.Statuses.Clear();
        await ClickTextAsync(dialogs, "Try again");

        Assert.Contains("No new suggestions.", dialogs.Markup);
    }

    [Fact]
    public async Task Focus_FollowsTheEditedLabel()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);

        await OpenAsync(page, "Books", "Novels");
        AssertFocused(context, page, "New name for Books");

        await page.InvokeAsync(() => page.Find("form.fm-label").SubmitAsync());
        AssertFocused(context, page, "Rename Novels");

        await ClickTextAsync(page, "Add label");
        AssertFocused(context, page, "Name of the new label");
        await AddAsync(page, "Pets");
        AssertFocused(context, page, "Spending for Pets");
    }

    [Fact]
    public async Task Focus_AfterARemoval_GoesToTheOpenFieldOfTheNextLabel()
    {
        _server.Add("Art").Add("Books");
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);
        await ClickAsync(page, "Rename Books");

        await RemoveAsync(page, dialogs, "Art");

        AssertFocused(context, page, "New name for Books");
    }

    [Theory]
    [InlineData("add")]
    [InlineData("rename")]
    [InlineData("remove")]
    public async Task Focus_StaysWhereTheUserWentWhileAnAnswerWasOnItsWay(string change)
    {
        _server.Add("Books").Add("Rent");
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);
        if (change == "add") await ClickTextAsync(page, "Add label");
        if (change == "rename") await OpenAsync(page, "Books", "Novels");
        var question = change == "remove" ? await AskToRemoveAsync(page, dialogs, "Books") : null;
        _server.Hold();
        var save = change switch
        {
            "add" => AddAsync(page, "Pets"),
            "rename" => page.InvokeAsync(() => page.Find("form.fm-label--edited").SubmitAsync()),
            _ => DialogButtonAsync(dialogs, "Remove"),
        };
        page.WaitForAssertion(() => Assert.Matches("Adding…|Saving…|Removing…", page.Markup));
        var before = FocusCalls(context);

        await page.InvokeAsync(() => page.Find("[aria-label='Spending for Rent']").FocusInAsync(new FocusEventArgs()));
        _server.Release();
        await save;
        if (question is not null) await question;

        Assert.DoesNotMatch("Adding…|Saving…|Removing…", page.Markup);
        Assert.Equal(before, FocusCalls(context));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Add_ShowsThePageOfTheNewLabel_UnlessTheUserWentOnInTheList(bool goesOn, int expected)
    {
        for (var number = 1; number <= 21; number++) _server.Add($"Label {number:00}");
        await using var context = Context();
        var page = Loaded(context);
        await ClickTextAsync(page, "Next");
        await ClickTextAsync(page, "Add label");
        Assert.Contains("Page 2 of 2", page.Markup);
        _server.Hold();
        var save = AddAsync(page, "Art");
        page.WaitForAssertion(() => Assert.Contains("Adding…", page.Markup));

        if (goesOn) await page.InvokeAsync(() => page.Find("select").FocusInAsync(new FocusEventArgs()));
        _server.Release();
        await save;

        Assert.Contains($"Page {expected} of 2", page.Markup);
    }

    [Fact]
    public async Task Focus_AfterRemovingTheLastLabel_StaysInTheOpenAddField()
    {
        _server.Add("Books");
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);
        await ClickTextAsync(page, "Add label");

        await RemoveAsync(page, dialogs, "Books");

        AssertFocused(context, page, "Name of the new label");
    }

    [Fact]
    public async Task Rename_ToSalary_ProtectsTheLabel_SoItOffersNoUndo()
    {
        _server.Add("Pay");
        await using var context = Context();
        var page = Loaded(context);

        await RenameAsync(page, "Pay", "Salary");

        Assert.Equal("Pay is now Salary.", _messages.Current?.Text);
        Assert.Null(_messages.Current?.Action);
        AssertFocused(context, page, "Why Salary is always kept");
    }

    [Fact]
    public async Task Rename_UndoFailed_SaysSo_AndKeepsTheNewName()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await RenameAsync(page, "Books", "Novels");
        _server.Statuses["update-name"] = HttpStatusCode.InternalServerError;

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal($"Novels was not renamed back. {_failure}", _messages.Current?.Text);
        Assert.Equal(["Novels"], Names(page));
    }

    [Theory]
    [InlineData("Stories", "Novels was changed by someone else meanwhile. It is now Stories.")]
    [InlineData(null, "Novels was removed by someone else meanwhile.")]
    public async Task Rename_UndoAfterSomeoneElsesChange_ShowsWhatIsStored_WithoutTryAgain(string? stored, string message)
    {
        _server.Add("Art").Add("Books").Add("Rent");
        await using var context = Context();
        var page = Loaded(context);
        await RenameAsync(page, "Books", "Novels");
        if (stored is null) _server.Remove("Books");
        else _server.Change("Books", stored);
        _server.Statuses["update-name"] = HttpStatusCode.PreconditionFailed;

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal(message, _messages.Current?.Text);
        Assert.Null(_messages.Current?.Action);
        // The row keeps its place.
        Assert.Equal(stored is null ? ["Art", "Rent"] : ["Art", stored, "Rent"], Names(page));
        Assert.Equal([null, "Novels"], _server.Expected);
    }

    [Fact]
    public async Task Spending_UndoAfterSomeoneElsesChange_ShowsWhatIsStored_WithoutTryAgain()
    {
        _server.Add("Rent", "Essential");
        await using var context = Context();
        var page = Loaded(context);
        await SpendAsync(page, "Rent", "Want");
        _server.Change("Rent", "Rent", "Investment");
        _server.Statuses["add-classification"] = HttpStatusCode.PreconditionFailed;

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal("Rent was changed by someone else meanwhile. Spending is now Investment.", _messages.Current?.Text);
        Assert.Null(_messages.Current?.Action);
        Assert.Equal("Investment", Spending(page, "Rent"));
        Assert.Equal([null, "Want"], _server.Expected);
    }

    [Fact]
    public async Task Spending_PickedWhileARefusedUndoIsOnItsWay_IsSentAsAnOrdinaryChange()
    {
        _server.Add("Rent", "Essential");
        await using var context = Context();
        var page = Loaded(context);
        await SpendAsync(page, "Rent", "Want");
        _server.Hold(HttpStatusCode.PreconditionFailed);
        var undo = page.InvokeAsync(_messages.PressAsync);

        await SpendAsync(page, "Rent", "Investment");
        _server.Release();
        await undo;

        Assert.Equal("Investment", Spending(page, "Rent"));
        Assert.Equal([null, "Want", null], _server.Expected);
    }

    [Fact]
    public async Task Spending_UndoAfterARefusedOne_OffersTheStoredType()
    {
        _server.Add("Rent", "Essential");
        await using var context = Context();
        var page = Loaded(context);
        await SpendAsync(page, "Rent", "Want");
        _server.Change("Rent", "Rent", "Investment");
        _server.Hold(HttpStatusCode.PreconditionFailed);
        var undo = page.InvokeAsync(_messages.PressAsync);
        await SpendAsync(page, "Rent", "Want");
        _server.Release();
        await undo;

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal("Investment", _server.Sent("add-classification")[^1]);
    }

    [Fact]
    public async Task Rename_RefusedUndo_ClosesAnUntouchedFieldWithTheOldName()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await RenameAsync(page, "Books", "Novels");
        await ClickAsync(page, "Rename Novels");
        _server.Change("Books", "Stories");
        _server.Statuses["update-name"] = HttpStatusCode.PreconditionFailed;

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Empty(page.FindAll("[aria-label^='New name']"));
        Assert.Equal(["Stories"], Names(page));
    }

    [Fact]
    public async Task Add_AfterAFailedLoad_ShowsTheList()
    {
        _server.Statuses["get-count"] = HttpStatusCode.InternalServerError;
        await using var context = Context();
        var page = context.Render<AdminLabelPage>();
        page.WaitForAssertion(() => Assert.Contains("Couldn’t load the labels.", page.Markup));
        _server.Statuses.Clear();

        await ClickTextAsync(page, "Add label");
        await AddAsync(page, "Books");

        Assert.DoesNotContain("Couldn’t load the labels.", page.Markup);
        Assert.Equal(["Books"], Names(page));
    }

    [Fact]
    public async Task AddLabel_EndsTheSearch_WhoseFieldItReplaces()
    {
        _server.Add("Rent").Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await page.InvokeAsync(() => page.Find("[type=search]").InputAsync(new ChangeEventArgs { Value = "boo" }));

        await ClickTextAsync(page, "Add label");

        Assert.Equal(["Books", "Rent"], Names(page));
    }

    [Theory]
    [InlineData(false, "Books was not changed to Want. " + _failure)]
    [InlineData(true, null)]
    public async Task SpendingFailure_AfterLeaving_IsToldOnlyToWhoIsStillSignedIn(bool signsOut, string? expected)
    {
        _server.Add("Books", "Essential");
        await using var context = Context();
        var page = Loaded(context);
        _server.Hold(HttpStatusCode.InternalServerError);
        var save = SpendAsync(page, "Books", "Want");

        await LeaveAsync(context, signsOut);
        _server.Release();
        await save;

        Assert.Equal(expected, _messages.Current?.Text);
        Assert.Null(_messages.Current?.Action);
    }

    [Theory]
    [InlineData(false, "Pets was not added. " + _failure)]
    [InlineData(true, null)]
    public async Task AddFailure_AfterLeaving_IsToldOnlyToWhoIsStillSignedIn(bool signsOut, string? expected)
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await ClickTextAsync(page, "Add label");
        _server.Hold(HttpStatusCode.InternalServerError);
        var save = AddAsync(page, "Pets");
        page.WaitForAssertion(() => Assert.Contains("Adding…", page.Markup));

        await LeaveAsync(context, signsOut);
        _server.Release();
        await save;

        Assert.Equal(expected, _messages.Current?.Text);
    }

    [Fact]
    public async Task Refresh_WhenTheLastPageIsNoLongerNeeded_ShowsTheOneBefore()
    {
        for (var number = 1; number <= 21; number++) _server.Add($"Label {number:00}");
        _server.Suggestions = [new("Cycling", "Invented rationale", [])];
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);
        await page.InvokeAsync(() => page.Find("[type=search]").InputAsync(new ChangeEventArgs { Value = "Label" }));
        await ClickTextAsync(page, "Next");
        await RenameAsync(page, "Label 21", "Zoo");

        await ClickAsync(page, "Suggest labels");
        dialogs.WaitForAssertion(() => Assert.Contains("Cycling", dialogs.Markup));
        await ClickAsync(dialogs, "Add Cycling");

        Assert.Equal(20, Names(page).Count);
    }

    [Theory]
    [InlineData("update-name")]
    [InlineData("add-classification")]
    [InlineData("delete")]
    public async Task Remove_EndsTheFailedChangeOfThatLabel_ThatStillWaitsToBeTold(string failing)
    {
        _server.Add("Books", "Want").Add("Rent", "Want");
        await using var context = Context();
        var dialogs = context.Render<MudDialogProvider>();
        var page = Loaded(context);
        await SpendAsync(page, "Rent", "Essential");
        _server.Statuses[failing] = HttpStatusCode.InternalServerError;
        // Waits, because the Undo for Rent is still there.
        if (failing == "update-name")
        {
            await RenameAsync(page, "Books", "Novels");
            await ClickAsync(page, "Cancel");
        }
        else if (failing == "add-classification") await SpendAsync(page, "Books", "Essential");
        else await RemoveAsync(page, dialogs, "Books");
        Assert.Equal("Rent is now Essential.", _messages.Current?.Text);
        _server.Statuses.Clear();

        await RemoveAsync(page, dialogs, "Books");
        Assert.Equal("Books removed.", _messages.Current?.Text);
        await page.InvokeAsync(() => _messages.Close(_messages.Current!));

        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task Spending_StillQueuedAfterLeaving_IsSent_AndASignOutIsStillNoticed()
    {
        _server.Add("Books", "Essential");
        await using var context = Context();
        var page = Loaded(context);
        _server.Hold();
        var first = SpendAsync(page, "Books", "Want");
        await SpendAsync(page, "Books", "Investment");
        await LeaveAsync(context, signsOut: false);

        // The second type is sent now and waits for its answer; the page must still hear about a sign-out.
        await _server.HoldNext();
        _login.VerifyRemove(login => login.LogginStateChanged -= It.IsAny<Action<bool>>(), Times.Never);
        _server.Release();
        await first;

        Assert.Equal(["Want", "Investment"], _server.Sent("add-classification"));
        _login.VerifyRemove(login => login.LogginStateChanged -= It.IsAny<Action<bool>>());
    }

    [Fact]
    public async Task Add_LeadsToTheNewLabel_NotToAKnownOneOfThatName()
    {
        _server.Add("Books");
        await using var context = Context();
        var page = Loaded(context);
        await ClickTextAsync(page, "Add label");

        await AddAsync(page, "Books");

        Assert.Equal("2", page.Find("form.fm-label--added").GetAttribute("data-label"));
    }

    [Theory]
    [InlineData("Admin/AddLabel")]
    [InlineData("Admin/EditLabel/5")]
    public async Task OldAddress_LeadsToTheList(string address)
    {
        Assert.Equal(["/Admin/AddLabel", "/Admin/EditLabel/{LabelId:int}"],
            typeof(LegacyLabelRoutes).GetCustomAttributes<RouteAttribute>().Select(route => route.Template).Order());
        await using var context = Context();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(address);

        context.Render<LegacyLabelRoutes>();

        Assert.EndsWith("/Admin/Labels", navigation.Uri);
    }

    private IRenderedComponent<AdminLabelPage> Loaded(BunitContext context)
    {
        var page = context.Render<AdminLabelPage>();
        NoteControls(page);
        page.OnMarkupUpdated += (_, _) => NoteControls(page);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("form.fm-label")));
        return page;
    }

    private static int FocusCalls(BunitContext context) =>
        context.JSInterop.Invocations.Count(call => call.Identifier == "Blazor._internal.domWrapper.focus");

    // Compares with the page as it is now: focusing a control that is gone breaks the page in a browser.
    private void AssertFocused(BunitContext context, IRenderedComponent<AdminLabelPage> page, string name)
    {
        var focus = context.JSInterop.Invocations.Last(call => call.Identifier == "Blazor._internal.domWrapper.focus");
        Assert.Equal(name, _controlNames[((ElementReference)focus.Arguments[0]!).Id]);
        Assert.Single(page.FindAll($"[aria-label='{name}']"));
    }

    // bUnit shows the reference of a control only in the render that created it.
    private void NoteControls(IRenderedComponent<AdminLabelPage> page)
    {
        foreach (var control in page.FindAll("input, select, button"))
            if (control.GetAttribute("blazor:elementReference") is string { Length: > 0 } id)
                _controlNames[id] = control.GetAttribute("aria-label") ?? control.TextContent.Trim();
    }

    private static List<string> Names(IRenderedComponent<AdminLabelPage> page) =>
        [.. page.FindAll("select").Select(select => select.GetAttribute("aria-label")!["Spending for ".Length..])];

    private static string? Spending(IRenderedComponent<AdminLabelPage> page, string label) =>
        page.Find($"[aria-label='Spending for {label}']").GetAttribute("value");

    private static Task ClickAsync<T>(IRenderedComponent<T> cut, string name) where T : IComponent =>
        cut.InvokeAsync(() => cut.Find($"[aria-label='{name}']").ClickAsync(new MouseEventArgs()));

    private static Task ClickTextAsync<T>(IRenderedComponent<T> cut, string text) where T : IComponent =>
        cut.InvokeAsync(() => cut.FindAll("button").Single(button => button.TextContent.Trim() == text).ClickAsync(new MouseEventArgs()));

    private static Task DialogButtonAsync(IRenderedComponent<MudDialogProvider> dialogs, string text) => ClickTextAsync(dialogs, text);

    private static async Task OpenAsync(IRenderedComponent<AdminLabelPage> page, string label, string typed)
    {
        await ClickAsync(page, $"Rename {label}");
        await page.InvokeAsync(() => page.Find($"[aria-label='New name for {label}']").InputAsync(new ChangeEventArgs { Value = typed }));
    }

    private static async Task RenameAsync(IRenderedComponent<AdminLabelPage> page, string label, string typed)
    {
        await OpenAsync(page, label, typed);
        await page.InvokeAsync(() => page.Find("form.fm-label--edited").SubmitAsync());
    }

    private static Task SpendAsync(IRenderedComponent<AdminLabelPage> page, string label, string type) =>
        page.InvokeAsync(() => page.Find($"[aria-label='Spending for {label}']").ChangeAsync(new ChangeEventArgs { Value = type }));

    private static async Task AddAsync(IRenderedComponent<AdminLabelPage> page, string name)
    {
        await page.InvokeAsync(() => page.Find("[aria-label='Name of the new label']").InputAsync(new ChangeEventArgs { Value = name }));
        await page.InvokeAsync(() => page.Find("form.fm-labels-tools").SubmitAsync());
    }

    /// <summary>Opens the question. The returned task ends once it is answered and the answer is handled.</summary>
    private static async Task<Task> AskToRemoveAsync(IRenderedComponent<AdminLabelPage> page, IRenderedComponent<MudDialogProvider> dialogs, string label)
    {
        var question = ClickAsync(page, $"Remove {label}");
        await dialogs.WaitForAssertionAsync(() => Assert.NotEmpty(dialogs.FindAll(".mud-dialog button")));
        return question;
    }

    private static async Task RemoveAsync(IRenderedComponent<AdminLabelPage> page, IRenderedComponent<MudDialogProvider> dialogs, string label)
    {
        var question = await AskToRemoveAsync(page, dialogs, label);
        await DialogButtonAsync(dialogs, "Remove");
        await question;
    }

    private async Task LeaveAsync(BunitContext context, bool signsOut)
    {
        if (signsOut)
        {
            _login.Raise(login => login.LogginStateChanged += null, false);
            _messages.EndSession();
        }

        await context.Renderer.Dispatcher.InvokeAsync(context.DisposeComponentsAsync);
    }

    private BunitContext Context()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddStatusMessages();
        context.Services.AddSingleton(new FinancialLabelHttpClient(new HttpClient(_server) { BaseAddress = new("http://localhost/") }));
        context.Services.AddSingleton(_login.Object);
        context.ComponentFactories.AddStub<LabelSetterProgressCard>();
        _messages = context.Services.GetRequiredService<StatusMessages>();
        return context;
    }

    /// <summary>Keeps labels as the real server does, unless a test gives an address another status.</summary>
    private sealed class Server : HttpMessageHandler
    {
        private readonly List<FinancialLabel> _labels = [];
        private readonly List<(string Address, string Value)> _sent = [];
        private TaskCompletionSource? _held;
        private TaskCompletionSource? _arrived;
        private HttpStatusCode _heldStatus;

        public Dictionary<string, HttpStatusCode> Statuses { get; } = [];
        public List<LabelSuggestion> Suggestions { get; set; } = [];
        public bool RenameAnswer { get; set; } = true;
        /// <summary>The value each change expected to replace.</summary>
        public List<string?> Expected { get; } = [];

        /// <summary>What another administrator does meanwhile.</summary>
        public void Change(string name, string newName, string? spending = null)
        {
            var label = _labels.Single(item => item.Name == name);
            label.Name = newName;
            if (spending is not null)
                label.Classifications = [new() { LabelId = label.Id, Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = spending }];
        }

        public void Remove(string name) => _labels.RemoveAll(item => item.Name == name);

        public Server Add(string name, string? spending = null)
        {
            var id = _labels.Count + 1;
            _labels.Add(new()
            {
                Id = id,
                Name = name,
                Classifications = spending is null ? [] : [new() { LabelId = id, Kind = FinancialLabelClassificationCatalog.SpendingNecessityKind, Value = spending }]
            });
            return this;
        }

        public List<string> Sent(string address) => [.. _sent.Where(request => request.Address == address).Select(request => request.Value)];

        /// <summary>The next changes wait for <see cref="Release"/>; the first of them gets this status.</summary>
        public void Hold(HttpStatusCode status = HttpStatusCode.OK) =>
            (_held, _heldStatus) = (new(TaskCreationOptions.RunContinuationsAsynchronously), status);

        public void Release() => _held!.SetResult();

        /// <summary>Answers what waits, and ends when the change after it has arrived and waits too.</summary>
        public async Task HoldNext()
        {
            var answered = _held!;
            var arrived = _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Hold();
            answered.SetResult();
            await arrived.Task;
        }

        private Func<object> Expect(string? expected, Func<object> answer)
        {
            Expected.Add(expected);
            return answer;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.Segments[^1];
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            var status = Statuses.GetValueOrDefault(address, HttpStatusCode.OK);
            Func<object> answer = address switch
            {
                "get-count" => () => _labels.Count,
                "get-by-index-and-count" => () => _labels,
                // Asked only after a rename that changed nothing: the label is gone.
                "get-by-id" => () => null!,
                "suggestions" => () => Suggestions,
                "update-name" => Expect(query["expectedName"], Note(address, query["name"]!, () => RenameAnswer)),
                "delete" => Note(address, query["id"]!, () => true),
                "add" => Note(address, (await request.Content!.ReadFromJsonAsync<AddFinancialLabel>(cancellationToken))!.Name, () =>
                {
                    Add(_sent[^1].Value);
                    return true;
                }),
                "add-classification" => await ClassifyAsync(),
                _ => throw new InvalidOperationException(address),
            };

            async Task<Func<object>> ClassifyAsync()
            {
                var sent = (await request.Content!.ReadFromJsonAsync<AddFinancialLabelClassification>(cancellationToken))!;
                return Expect(sent.ExpectedValue, Note(address, sent.Value, () => true));
            }

            if (_held is not null && request.Method != HttpMethod.Get)
            {
                _arrived?.TrySetResult();
                await _held.Task;
                if (_heldStatus != HttpStatusCode.OK) (status, _heldStatus) = (_heldStatus, HttpStatusCode.OK);
            }

            return new(status)
            {
                Content = status == HttpStatusCode.OK ? JsonContent.Create(answer()) : new StringContent(status == HttpStatusCode.Conflict ? _refusal : "")
            };
        }

        private Func<object> Note(string address, string value, Func<object> answer)
        {
            _sent.Add((address, value));
            return answer;
        }
    }
}