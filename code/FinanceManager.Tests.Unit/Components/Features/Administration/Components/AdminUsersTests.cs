using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.Components.Users;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.GiftCodes;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public sealed class AdminUsersTests : IAsyncDisposable
{
    private const string _script = "./_content/FinanceManager.Components/Features/Administration/Components/AdminUsers.razor.js";
    private const string _notSaved = "Not saved. Nothing has changed.";
    private const string _notConfirmed = "The server did not confirm this change, so it may or may not have been made. Reload the page to check.";
    private const string _passwordNotConfirmed = "The server did not confirm the new password, so it may or may not be in use. You can safely save it again.";
    private const string _codeNotConfirmed = "The server did not confirm this, so a code may exist. Check the Gift codes page before you create another.";
    private const string _revokeNotConfirmed = "The server did not confirm this, so the code may still work. Check the Gift codes page if this stays so.";
    private static readonly DateTime _today = new(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc);

    private readonly BunitContext _context = new();
    private readonly Api _api = new();
    private readonly BunitJSInterop _page;
    private readonly StatusMessages _messages;
    private readonly Mock<IUserService> _profiles = new();

    public AdminUsersTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _page = _context.JSInterop.SetupModule(_script).SetupModule("attach", _ => true);
        _page.Mode = JSRuntimeMode.Loose;
        _context.Services.AddMudServices();
        _messages = _context.AddStatusMessages();
        HttpClient client = new(_api) { BaseAddress = new("http://localhost/") };
        _context.Services.AddSingleton(new AdministrationUsersHttpClient(client));
        _context.Services.AddSingleton(new GiftCodeHttpClient(client));
        _context.Services.AddSingleton(_profiles.Object);
        _context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(_today));
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 1, UserName = "admin@example.test", Password = string.Empty, UserRole = UserRole.Admin, Token = "t" });
        _context.Services.AddSingleton(login.Object);
        _profiles.Setup(x => x.GetUser(It.IsAny<int>())).ReturnsAsync((int id) => new()
        {
            UserId = id,
            Login = "x",
            FirstName = "Nora",
            LastName = $"Number {id}",
            CreationDate = new(2025, 3, 2),
        });

        Add(1, "admin@example.test", 10, daysAgo: 0, role: UserRole.Admin);
        Add(2, "nora.lind@example.test", 990, daysAgo: 3);
        Add(3, "emil.krol@example.test", 850, daysAgo: 1);
        Add(4, "zoe.never@example.test", 0, daysAgo: null);
        Add(5, "ida.pro@example.test", 0, daysAgo: 40, plan: PricingLevel.Premium);
    }

    // Asked for late: after the first request no service can be added.
    private NavigationManager Navigation => _context.Services.GetRequiredService<NavigationManager>();

    public ValueTask DisposeAsync() => _context.DisposeAsync();

    // ---- The list

    [Fact]
    public void List_ShowsNewestSignInFirst_WithRoleOwnMarkAndUse()
    {
        var page = Render();

        Assert.Equal([1, 3, 2, 5, 4], Rows(page));
        Assert.Contains("(you)", Row(page, 1).TextContent);
        Assert.Contains("Administrator", Row(page, 1).TextContent);
        Assert.DoesNotContain("Administrator", Row(page, 2).TextContent);
        Assert.Contains("99% used", Row(page, 2).TextContent);
        Assert.Contains("3 days ago", Row(page, 2).TextContent);
        Assert.Contains("Never signed in", Row(page, 4).TextContent);
        Assert.Equal("GET /api/AdministrationUsers/GetUsers/0/2147483647", Assert.Single(_api.Requests));
    }

    [Fact]
    public async Task List_WhileLoading_ShowsASkeleton_ThenTheUsers()
    {
        var answer = _api.Hold("GetUsers");
        var page = _context.Render<AdminUsers>();

        Assert.Equal("true", page.Find(".fm-users.fm-content-position .fm-users-list").GetAttribute("aria-busy"));
        Assert.Equal("Loading the users", page.Find("[role=status]").TextContent);
        Assert.Equal("true", page.Find(".fm-users-skeleton").GetAttribute("aria-hidden"));
        Assert.Equal(10, page.FindAll(".fm-users-skeleton .fm-users-row").Count);
        Assert.True(page.Find(".fm-users-search input").HasAttribute("disabled"));
        Assert.True(page.Find(".fm-users-filter select").HasAttribute("disabled"));
        Assert.Empty(page.FindAll("button.fm-users-row"));
        Assert.Empty(_page.Invocations);
        var wrapper = page.Find(".fm-users");

        await page.InvokeAsync(answer.SetResult);

        page.WaitForAssertion(() => Assert.Equal([1, 3, 2, 5, 4], Rows(page)));
        Assert.Empty(page.FindAll(".fm-users-skeleton"));
        Assert.Empty(page.FindAll("[role=status]"));
        Assert.Equal("false", page.Find(".fm-users-list").GetAttribute("aria-busy"));
        Assert.False(page.Find(".fm-users-search input").HasAttribute("disabled"));
        Assert.False(page.Find(".fm-users-filter select").HasAttribute("disabled"));
        Assert.Equal(wrapper.ClassName, page.Find(".fm-users").ClassName);
        page.WaitForAssertion(() => Assert.Single(_context.JSInterop.Invocations["import"]));
    }

    [Fact]
    public async Task List_LoadFails_SaysSo_AndTriesAgain()
    {
        _api.Fail("GetUsers");
        var page = _context.Render<AdminUsers>();
        page.WaitForAssertion(() => Assert.Contains("Unable to load the users", page.Find(".mud-alert").TextContent));
        Assert.Null(_messages.Current);
        Assert.Empty(page.FindAll(".fm-users-skeleton"));

        _api.Repair("GetUsers");
        await page.Find(".mud-alert button").ClickAsync(new());
        Assert.Equal(5, Rows(page).Length);
        Assert.Empty(page.FindAll(".mud-alert"));
    }

    [Fact]
    public async Task List_LongerThanAPage_ShowsMoreOnRequest_AndMovesTheKeyboardThere()
    {
        for (var id = 10; id < 80; id++) Add(id, $"user{id}@example.test", 0, daysAgo: 100);
        var page = Render();

        Assert.Equal(50, Rows(page).Length);
        Assert.Contains("Show 25 more of 25", page.Find(".fm-users-more").TextContent);
        await page.Find(".fm-users-more").ClickAsync(new MouseEventArgs { Detail = 0 });

        Assert.Equal(75, Rows(page).Length);
        Assert.Empty(page.FindAll(".fm-users-more"));
        Assert.Equal($"user-{Rows(page)[50]}", Last("focus")[0]);
    }

    [Fact]
    public async Task Search_FindsPartOfTheAddress_AndCanBeCleared()
    {
        var page = Render();

        page.Find(".fm-users-search input").Input(" KROL ");
        Assert.Equal([3], Rows(page));

        page.Find(".fm-users-search input").Input("nobody");
        Assert.Contains("No user matches “nobody”.", page.Markup);

        await page.Find("[aria-label='Clear the search']").ClickAsync(new());
        Assert.Equal(5, Rows(page).Length);
        Assert.Equal("search", Last("focus")[0]);
    }

    [Theory]
    [InlineData("NearLimit", new[] { 2, 3 })]
    [InlineData("NeverSignedIn", new[] { 4 })]
    [InlineData("Everyone", new[] { 1, 3, 2, 5, 4 })]
    public void Filter_ShowsOnlyMatchingUsers(string filter, int[] expected)
    {
        var page = Render();
        page.Find(".fm-users-filter select").Change(filter);
        Assert.Equal(expected, Rows(page));
    }

    [Fact]
    public void Filter_ShowsHowManyEachHas()
    {
        var options = Render().FindAll(".fm-users-filter option").Select(x => x.TextContent.Trim());
        Assert.Equal(["Everyone (5)", "Near the limit (2)", "Never signed in (1)"], options);
    }

    // ---- Opening, switching, closing

    [Fact]
    public async Task Open_ShowsThePersonAndKeepsTheListAsItIs()
    {
        var page = Render();
        var before = page.Find(".fm-users-list").TextContent;

        await Row(page, 2).ClickAsync(new());

        Assert.EndsWith("Admin/Users?user=2", Navigation.Uri);
        Assert.Equal("true", Row(page, 2).GetAttribute("aria-expanded"));
        Assert.Contains("fm-users-panel--open", page.Find(".fm-users-panel").ClassName);
        Assert.Contains("nora.lind@example.test", page.Find(".fm-user h2").TextContent);
        Assert.Contains("Nora Number 2, joined", page.Find(".fm-user-facts").TextContent);
        Assert.Contains("990", page.Find(".fm-user-use").TextContent);
        Assert.Equal(before, page.Find(".fm-users-list").TextContent);
        Assert.Equal([2, null, null], Last("placed"));
    }

    [Fact]
    public async Task List_IsCentered_UntilTheCardFirstOpens()
    {
        var page = Render();
        Assert.Contains("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await Row(page, 2).ClickAsync(new());
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);

        await page.InvokeAsync(() => _context.Services.GetRequiredService<NavigationManager>().NavigateTo("Admin/Users"));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".fm-users-panel--open")));
        Assert.DoesNotContain("fm-content-position--centered", page.Find(".fm-content-position").ClassName);
    }

    [Fact]
    public async Task Close_AfterOpeningFromTheList_GoesOneStepBack()
    {
        var page = Render();
        await Row(page, 2).ClickAsync(new());
        await Row(page, 3).ClickAsync(new());

        await page.Find(".fm-users-close").ClickAsync(new());
        // Going back takes a moment; a second press must not take a second step.
        await page.Find(".fm-users-close").ClickAsync(new());

        Assert.Single(_context.JSInterop.Invocations["history.back"]);
    }

    [Fact]
    public void Back_ClosesThePerson()
    {
        var page = Render("?user=2");
        Assert.Single(page.FindAll(".fm-users-panel--open"));

        Navigation.NavigateTo("Admin/Users");

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".fm-users-panel--open")));
        Assert.True(page.Find(".fm-users-panel").HasAttribute("inert"));
        Assert.Equal([null, 2, null], Last("placed"));
    }

    [Fact]
    public async Task Link_OpensThePerson_AndClosingStaysOnThePage()
    {
        var page = Render("?user=3");
        Assert.Contains("emil.krol@example.test", page.Find(".fm-user h2").TextContent);

        await Row(page, 3).ClickAsync(new());

        Assert.EndsWith("Admin/Users", Navigation.Uri);
        Assert.Empty(_context.JSInterop.Invocations["history.back"]);
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".fm-users-panel--open")));
    }

    [Theory]
    [InlineData("99")]
    [InlineData("oops")]
    [InlineData("99999999999")]
    [InlineData("")]
    public void Link_ToNobody_LeadsToTheList(string user)
    {
        var page = Render($"?user={user}");
        Assert.EndsWith("Admin/Users", Navigation.Uri);
        Assert.Empty(page.FindAll(".fm-users-panel--open"));
    }

    [Fact]
    public async Task Profile_NotLoaded_SaysSo_AndTriesAgainWhenOpenedAgain()
    {
        _profiles.SetupSequence(x => x.GetUser(2)).ReturnsAsync((User?)null).ReturnsAsync(new User { Login = "x", FirstName = "Nora", CreationDate = _today });
        var page = Render("?user=2");
        page.WaitForAssertion(() => Assert.Contains("could not be loaded", page.Find(".fm-user-facts").TextContent));

        await Row(page, 3).ClickAsync(new());
        await Row(page, 2).ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("Nora, joined", page.Find(".fm-user-facts").TextContent));
    }

    // ---- The keyboard

    [Fact]
    public async Task ArrowKeys_MoveAlongTheList_AndOnlyAnOpenPersonFollows()
    {
        var page = Render();

        await page.Find(".fm-users-search input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("user-1", Last("focus")[0]);
        await Row(page, 1).KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("user-3", Last("focus")[0]);
        await Row(page, 1).KeyDownAsync(new KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Equal("search", Last("focus")[0]);
        await Row(page, 4).KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("user-4", Last("focus")[0]);
        Assert.DoesNotContain("user=", Navigation.Uri);

        await Row(page, 3).ClickAsync(new());
        await Row(page, 3).KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.EndsWith("?user=2", Navigation.Uri);
    }

    [Fact]
    public async Task ArrowKey_Held_OpensThePersonWhenItIsReleased()
    {
        var page = Render("?user=1");
        await Row(page, 1).KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown", Repeat = true });
        Assert.EndsWith("?user=1", Navigation.Uri);
        await Row(page, 3).KeyUpAsync(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.EndsWith("?user=3", Navigation.Uri);
    }

    [Fact]
    public async Task Enter_InTheSearch_OpensTheFirstMatch()
    {
        var page = Render();
        page.Find(".fm-users-search input").Input("krol");
        await page.Find(".fm-users-search input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });
        Assert.EndsWith("?user=3", Navigation.Uri);
    }

    [Fact]
    public async Task Escape_GoesBackOneStepAtATime()
    {
        var page = Render("?user=2");
        page.Find(".fm-users-search input").Input("nora");
        await Action(page, "password-2").ClickAsync(new());
        await Escape(page, "password");
        Assert.Equal("false", Action(page, "password-2").GetAttribute("aria-expanded"));
        await Escape(page, "search");
        Assert.Equal(5, Rows(page).Length);
        Assert.Single(page.FindAll(".fm-users-panel--open"));
        await Escape(page, "");
        Assert.EndsWith("Admin/Users", Navigation.Uri);
    }

    // ---- Gift codes

    [Fact]
    public async Task GiftCode_IsOfferedForHigherPlansOnly()
    {
        var page = Render("?user=2");
        Assert.Equal(["Create gift code for Basic", "Create gift code for Premium"], page.FindAll(".fm-user-button").Select(x => x.GetAttribute("aria-label")));
        await Row(page, 5).ClickAsync(new());
        Assert.Empty(page.FindAll(".fm-user-gift"));
    }

    [Fact]
    public async Task GiftCode_Created_IsShownWithTheAddressAsNote_AndStaysWhenLookingAtSomebodyElse()
    {
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());

        Assert.Equal("CODE-1", page.Find(".fm-user-code code").TextContent);
        Assert.Contains("Gift code for Basic created.", Message(page));
        Assert.Equal("nora.lind@example.test", _api.Note);
        Assert.Equal([true, "gift-2-Basic"], Last("settle"));

        await Row(page, 3).ClickAsync(new());
        Assert.Empty(page.FindAll(".fm-user-code"));
        await Row(page, 2).ClickAsync(new());
        Assert.Equal("CODE-1", page.Find(".fm-user-code code").TextContent);
    }

    [Fact]
    public async Task GiftCode_ForALongAddress_CutsTheNote()
    {
        Add(9, new string('a', 240) + "@example.test", 0, daysAgo: 0);
        var page = Render("?user=9");
        await page.Find(".fm-user-button").ClickAsync(new());
        Assert.Equal(new string('a', 200), _api.Note);
    }

    [Fact]
    public async Task GiftCode_Fails_ThenWorksAgain()
    {
        _api.Fail("gift-codes");
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        Assert.Contains(_notSaved, Message(page));
        Assert.Equal([false, null], Last("settle"));

        _api.Repair("gift-codes");
        await page.Find(".fm-user-button").ClickAsync(new());
        Assert.Contains("created", Message(page));
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, false, null)]
    [InlineData(HttpStatusCode.Conflict, false, "The code is no longer active, for example because it was already used. It cannot be undone.")]
    [InlineData(HttpStatusCode.Forbidden, true, "The code was not revoked and still works.")]
    [InlineData(HttpStatusCode.InternalServerError, true, _revokeNotConfirmed)]
    public async Task GiftCode_Undo_RevokesTheCode(HttpStatusCode answer, bool staysVisible, string? message)
    {
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        _api.Answers["revoke"] = (answer, null);

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Contains("POST /api/admin/gift-codes/1/revoke", _api.Requests);
        Assert.Equal(staysVisible ? 1 : 0, page.FindAll(".fm-user-code").Count);
        if (message is null) Assert.Null(_messages.Current);
        else Assert.Contains(message, Message(page));
        // Trying again makes sense only while the code works.
        Assert.Equal(staysVisible ? "Try again" : null, _messages.Current?.ActionName);
    }

    [Fact]
    public async Task GiftCode_Copy_WritesTheCodeToTheClipboard()
    {
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        await page.Find("[aria-label='Copy the code']").ClickAsync(new());

        Assert.Equal("CODE-1", Assert.Single(_context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);
        Assert.Contains("Code copied.", Message(page));
    }

    [Fact]
    public async Task GiftCode_Revoked_TakesTheOfferToCopyItAway()
    {
        _context.JSInterop.SetupVoid("navigator.clipboard.writeText", "CODE-1").SetException(new JSException("Not allowed."));
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        await page.Find("[aria-label='Copy the code']").ClickAsync(new());
        // The problem waits while the code can still be taken back.
        Assert.Equal("Undo", _messages.Current?.ActionName);

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Empty(page.FindAll(".fm-user-code"));
        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task GiftCode_PressedTwiceWhileSaving_IsCreatedOnce()
    {
        var answer = _api.Hold("gift-codes");
        var page = Render("?user=2");
        var first = page.Find(".fm-user-button").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Equal("true", page.Find(".fm-user-button").GetAttribute("aria-busy")));
        await page.Find(".fm-user-button").ClickAsync(new());
        answer.SetResult();
        await first;

        Assert.Single(_api.Requests, x => x == "POST /api/admin/gift-codes");
    }

    // ---- The role

    [Fact]
    public async Task Role_ChangesInTheListAtOnce_AndCanBeUndone()
    {
        var page = Render("?user=2");
        await Action(page, "role-2").ClickAsync(new());

        Assert.Contains("nora.lind@example.test is now an administrator.", Message(page));
        Assert.Contains("Administrator", Row(page, 2).TextContent);
        Assert.Contains("Remove as administrator", Action(page, "role-2").TextContent);

        await page.InvokeAsync(_messages.PressAsync);

        Assert.DoesNotContain("Administrator", Row(page, 2).TextContent);
        Assert.Equal("nora.lind@example.test: Role change undone.", Message(page));
        Assert.Equal(2, _api.Requests.Count(x => x == "PUT /api/User/UpdateUserRole"));
    }

    [Fact]
    public async Task Role_Refused_ShowsTheReasonOfTheApi()
    {
        _api.Answers["UpdateUserRole"] = (HttpStatusCode.Conflict, "Invented reason.");
        Add(6, "last.admin@example.test", 0, daysAgo: 2, role: UserRole.Admin);
        var page = Render("?user=6");
        await Action(page, "role-6").ClickAsync(new());

        Assert.Equal("last.admin@example.test: Invented reason.", Message(page));
        Assert.Contains("Administrator", Row(page, 6).TextContent);
    }

    [Fact]
    public async Task Role_Fails_ThenWorksAgain()
    {
        _api.Fail("UpdateUserRole");
        var page = Render("?user=2");
        await Action(page, "role-2").ClickAsync(new());
        Assert.Contains(_notSaved, Message(page));

        _api.Repair("UpdateUserRole");
        await Action(page, "role-2").ClickAsync(new());
        Assert.Contains("is now an administrator", Message(page));
    }

    [Fact]
    public void OwnCard_OffersNeitherRoleNorRemoval()
    {
        var page = Render("?user=1");
        Assert.Empty(page.FindAll("[data-spot=role-1], [data-spot=remove-1]"));
        Assert.NotNull(Action(page, "password-1"));
    }

    // ---- The password

    [Fact]
    public async Task Password_OfTwelveLettersOnly_IsSaved()
    {
        var page = Render("?user=2");
        await TypePassword(page, "twelveletter");

        Assert.Contains("At least 12 characters.", page.Find("#fm-user-password-rule").TextContent);
        Assert.Contains("New password saved", Message(page));
    }

    [Theory]
    [InlineData("", "Type a password first.")]
    [InlineData("elevenchars", "Use 12 to 128 characters")]
    public async Task Password_BreakingTheRule_IsNotSent(string password, string error)
    {
        var page = Render("?user=2");
        await TypePassword(page, password);

        Assert.Equal(error, page.Find("#fm-user-password-error").TextContent);
        Assert.Equal("true", page.Find(".fm-user-password input").GetAttribute("aria-invalid"));
        Assert.DoesNotContain("PUT /api/User/UpdatePassword", _api.Requests);
        Assert.Equal(2, _page.Invocations["focusForm"].Count);
    }

    [Fact]
    public async Task Password_Saved_ClosesAndForgetsWhatWasTyped()
    {
        var page = Render("?user=2");
        await TypePassword(page, "Invented1234");

        Assert.Contains("New password saved for nora.lind@example.test.", Message(page));
        Assert.Equal("false", Action(page, "password-2").GetAttribute("aria-expanded"));
        Assert.Equal(string.Empty, page.Find(".fm-user-password input").GetAttribute("value"));
    }

    [Fact]
    public async Task Password_Fails_KeepsWhatWasTyped_ThenWorksAgain()
    {
        _api.Fail("UpdatePassword");
        var page = Render("?user=2");
        await TypePassword(page, "Invented1234");
        Assert.Contains(_notSaved, Message(page));
        Assert.Equal("Invented1234", page.Find(".fm-user-password input").GetAttribute("value"));

        _api.Repair("UpdatePassword");
        await page.Find(".fm-user-password").SubmitAsync();
        Assert.Contains("New password saved", Message(page));
    }

    [Fact]
    public async Task Message_ToldAgain_IsANewMessageWithItsOwnTime()
    {
        _api.Fail("UpdatePassword");
        var page = Render("?user=2");
        await TypePassword(page, "Invented1234");
        var first = _messages.Current;

        await page.Find(".fm-user-password").SubmitAsync();

        Assert.Contains(_notSaved, Message(page));
        Assert.NotSame(first, _messages.Current);
    }

    [Fact]
    public async Task Leaving_WhileTheScriptAttaches_DetachesIt()
    {
        // bUnit cannot hold back a module, so this one is a plain mock.
        var attaching = new TaskCompletionSource<IJSObjectReference>();
        var module = new Mock<IJSObjectReference>();
        module.Setup(x => x.InvokeAsync<IJSObjectReference>("attach", It.IsAny<object?[]?>())).Returns(new ValueTask<IJSObjectReference>(attaching.Task));
        var js = new Mock<IJSRuntime>();
        js.Setup(x => x.InvokeAsync<IJSObjectReference>("import", It.IsAny<object?[]?>())).ReturnsAsync(module.Object);
        _context.Services.AddSingleton(js.Object);
        var page = Render();
        page.WaitForAssertion(() => Assert.Contains(module.Invocations, x => x.Arguments[0] is "attach"));

        await page.InvokeAsync(async () => await page.Instance.DisposeAsync());
        var script = new Mock<IJSObjectReference>();
        attaching.SetResult(script.Object);

        page.WaitForAssertion(() => Assert.Contains(script.Invocations, x => x.Arguments[0] is "detach"));
        script.Verify(x => x.DisposeAsync(), Times.Once);
    }

    // ---- Removing

    [Fact]
    public async Task Remove_Cancelled_RemovesNothing()
    {
        var page = Render("?user=2");
        var (dialogs, pressed) = AskToRemove(page, 2);
        Assert.Contains("990 transactions", dialogs.Find(".mud-dialog").TextContent);
        // Escape itself is handled in JavaScript, so only the option can be checked here.
        Assert.True(dialogs.FindComponent<MudDialogContainer>().Instance.GetState(x => x.Options).CloseOnEscapeKey);

        await DialogButton(dialogs, "Cancel").ClickAsync(new());
        await pressed;

        Assert.DoesNotContain(_api.Requests, x => x.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.Contains(2, Rows(page));
        Assert.Equal("remove-2", Last("focus")[0]);
    }

    [Fact]
    public async Task Remove_Confirmed_RemovesTheUserOnce_AndClosesTheCard()
    {
        var page = Render("?user=2");
        var (dialogs, pressed) = AskToRemove(page, 2);
        await DialogButton(dialogs, "Remove").ClickAsync(new());
        await pressed;

        Assert.Single(_api.Requests, "DELETE /api/User/Delete/2");
        Assert.Equal([1, 3, 5, 4], Rows(page));
        Assert.Contains("nora.lind@example.test removed.", Message(page));
        Assert.EndsWith("Admin/Users", Navigation.Uri);
        // The focus goes to whoever took the place in the list.
        page.WaitForAssertion(() => Assert.Equal([null, 2, "user-5"], Last("placed")));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, null, _notSaved)]
    [InlineData(HttpStatusCode.InternalServerError, null, _notConfirmed)]
    [InlineData(HttpStatusCode.Conflict, "The last administrator stays.", "The last administrator stays.")]
    public async Task Remove_Fails_KeepsTheUser_ThenWorksAgain(HttpStatusCode status, string? body, string message)
    {
        _api.Answers["Delete"] = (status, body);
        var page = Render("?user=2");
        var (dialogs, pressed) = AskToRemove(page, 2);
        await DialogButton(dialogs, "Remove").ClickAsync(new());
        await pressed;
        Assert.Contains(message, Message(page));
        Assert.Contains(2, Rows(page));

        _api.Repair("Delete");
        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(".mud-dialog")));
        pressed = Action(page, "remove-2").ClickAsync(new());
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll(".mud-dialog")));
        await DialogButton(dialogs, "Remove").ClickAsync(new());
        await pressed;
        Assert.DoesNotContain(2, Rows(page));
    }

    [Fact]
    public async Task Remove_GoingBack_ClosesTheQuestionAndRemovesNothing()
    {
        var page = Render("?user=2");
        var (dialogs, pressed) = AskToRemove(page, 2);

        Navigation.NavigateTo("Admin/Users");

        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(".mud-dialog")));
        await pressed;
        Assert.DoesNotContain(_api.Requests, x => x.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.Contains(2, Rows(page));
    }

    [Fact]
    public async Task Remove_AnsweredWhenThePersonIsNoLongerOpen_RemovesNothing()
    {
        // The question closes with the card; this answer comes from one that did not.
        var answer = new TaskCompletionSource<DialogResult?>();
        var question = new Mock<IDialogReference>();
        question.Setup(x => x.Result).Returns(answer.Task);
        var dialogs = new Mock<IDialogService>();
        dialogs.Setup(x => x.ShowAsync<RemoveUserDialog>(It.IsAny<string?>(), It.IsAny<DialogParameters>(), It.IsAny<DialogOptions>())).ReturnsAsync(question.Object);
        _context.Services.AddSingleton(dialogs.Object);
        var page = Render("?user=2");
        var pressed = Action(page, "remove-2").ClickAsync(new());

        await Row(page, 3).ClickAsync(new());
        answer.SetResult(DialogResult.Ok(true));
        await pressed;

        Assert.DoesNotContain(_api.Requests, x => x.StartsWith("DELETE", StringComparison.Ordinal));
    }

    // ---- Answers that never come

    [Theory]
    [InlineData("password", _passwordNotConfirmed, "New password saved for nora.lind@example.test.")]
    [InlineData("role", _notConfirmed, "nora.lind@example.test is now an administrator.")]
    [InlineData("gift", _codeNotConfirmed, "nora.lind@example.test: Gift code for Basic created.")]
    [InlineData("remove", _notConfirmed, "nora.lind@example.test removed.")]
    public async Task LostAnswer_NeverSaysThatNothingHasChanged_AndCanBeTriedAgain(string action, string message, string messageAfterwards)
    {
        var path = PathOf(action);
        _api.Lose(path);
        var page = Render("?user=2");
        await Press(page, action);

        Assert.Equal($"nora.lind@example.test: {message}", Message(page));
        Assert.Contains(2, Rows(page));
        Assert.DoesNotContain("Administrator", Row(page, 2).TextContent);

        _api.Repair(path);
        await (action == "password" ? page.Find(".fm-user-password").SubmitAsync() : Press(page, action));
        Assert.Equal(messageAfterwards, Message(page));
    }

    [Fact]
    public async Task GiftCode_UndoWithoutAnAnswer_KeepsTheCodeAndTheUndo()
    {
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        _api.Lose("revoke");

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal($"nora.lind@example.test: {_revokeNotConfirmed}", Message(page));
        Assert.Single(page.FindAll(".fm-user-code"));
        Assert.Equal("Try again", _messages.Current?.ActionName);
    }

    // ---- Results that come late

    [Theory]
    [InlineData("password", true, "New password saved for nora.lind@example.test.")]
    [InlineData("password", false, "nora.lind@example.test: " + _notSaved)]
    [InlineData("role", true, "nora.lind@example.test is now an administrator.")]
    [InlineData("role", false, "nora.lind@example.test: " + _notSaved)]
    [InlineData("gift", true, "nora.lind@example.test: Gift code for Basic created.")]
    [InlineData("gift", false, "nora.lind@example.test: " + _notSaved)]
    [InlineData("remove", true, "nora.lind@example.test removed.")]
    [InlineData("remove", false, "nora.lind@example.test: " + _notSaved)]
    [InlineData("password", false, "nora.lind@example.test: " + _passwordNotConfirmed, null, true)]
    [InlineData("role", false, "nora.lind@example.test: " + _notConfirmed, null, true)]
    [InlineData("gift", false, "nora.lind@example.test: " + _codeNotConfirmed, null, true)]
    [InlineData("remove", false, "nora.lind@example.test: " + _notConfirmed, null, true)]
    [InlineData("role", false, "nora.lind@example.test: Invented reason.", "Invented reason.")]
    [InlineData("remove", false, "nora.lind@example.test: Invented reason.", "Invented reason.")]
    public async Task LateResult_NamesItsUser_AndLeavesTheOpenCardAlone(string action, bool isSaved, string message, string? refusal = null, bool isLost = false)
    {
        var path = PathOf(action);
        var answer = _api.Hold(path);
        if (isLost) _api.Lose(path);
        else if (!isSaved) _api.Fail(path);
        if (refusal is not null) _api.Answers[path] = (HttpStatusCode.Conflict, refusal);
        var page = Render("?user=2");
        var pressed = Press(page, action);
        page.WaitForAssertion(() => Assert.Contains(_api.Requests, x => x.Contains(path, StringComparison.Ordinal)));
        await Row(page, 3).ClickAsync(new());
        await Action(page, "password-3").ClickAsync(new());
        var focused = Focused();

        answer.SetResult();
        await pressed;

        page.WaitForAssertion(() => Assert.Equal(message, Message(page)));
        Assert.Equal([null, null], Last("settle"));
        Assert.Equal(focused, Focused());
        Assert.EndsWith("?user=3", Navigation.Uri);
        Assert.Equal("true", Action(page, "password-3").GetAttribute("aria-expanded"));
    }

    [Fact]
    public async Task RetryBelongsToThePage()
    {
        _api.Fail("gift-codes");
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        Assert.Equal("Try again", _messages.Current?.ActionName);

        _messages.LeavePage();
        Assert.Null(_messages.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Role_NotConfirmed_OffersNoTryAgain_BecauseSomebodyElseCanHaveDecidedSince(bool isUndo)
    {
        var page = Render("?user=2");
        if (isUndo) await Action(page, "role-2").ClickAsync(new());
        _api.Lose("UpdateUserRole");

        await (isUndo ? page.InvokeAsync(_messages.PressAsync) : Action(page, "role-2").ClickAsync(new()));

        Assert.Contains(_notConfirmed, Message(page));
        Assert.Null(_messages.Current?.ActionName);
    }

    [Fact]
    public async Task Message_NamesItsUser_AlsoWhenAnotherCardOpens()
    {
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        await Row(page, 3).ClickAsync(new());

        Assert.Equal("nora.lind@example.test: Gift code for Basic created.", Message(page));
        Assert.Equal("Undo", _messages.Current?.ActionName);
    }

    [Fact]
    public async Task Failure_ThatStillWaits_IsNotToldOnceItWorked()
    {
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        _api.Fail("UpdatePassword");
        await TypePassword(page, "Invented1234");
        Assert.Equal("Undo", _messages.Current?.ActionName);
        _api.Repair("UpdatePassword");
        await page.Find(".fm-user-password").SubmitAsync();
        Assert.Contains("New password saved", Message(page));

        await page.InvokeAsync(() => _messages.Close(_messages.Current!));

        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task GiftCode_CopyFailedTwiceThenRevoked_TellsNoCopyFailure()
    {
        _context.JSInterop.SetupVoid("navigator.clipboard.writeText", "CODE-1").SetException(new JSException("Not allowed."));
        var page = Render("?user=2");
        await page.Find(".fm-user-button").ClickAsync(new());
        await page.Find("[aria-label='Copy the code']").ClickAsync(new());
        await page.Find("[aria-label='Copy the code']").ClickAsync(new());

        await page.InvokeAsync(_messages.PressAsync);

        Assert.Null(_messages.Current);
    }

    // ---- Helpers

    private void Add(int id, string login, int used, int? daysAgo, PricingLevel plan = PricingLevel.Free, UserRole role = UserRole.User) => _api.Users.Add(new()
    {
        UserId = id,
        Login = login,
        PricingLevel = plan,
        UserRole = role,
        LastLoggedAt = daysAgo is int days ? _today.AddDays(-days) : null,
        RecordCapacity = new() { UsedCapacity = used, TotalCapacity = 1000 },
    });

    private IRenderedComponent<AdminUsers> Render(string query = "")
    {
        Navigation.NavigateTo("Admin/Users" + query);
        var page = _context.Render<AdminUsers>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".fm-users-row")));
        return page;
    }

    private static int[] Rows(IRenderedComponent<AdminUsers> page) =>
        [.. page.FindAll(".fm-users-row").Select(x => int.Parse(x.GetAttribute("data-spot")!["user-".Length..]))];

    private static IElement Row(IRenderedComponent<AdminUsers> page, int id) => page.Find($"[data-spot=user-{id}]");
    private static IElement Action(IRenderedComponent<AdminUsers> page, string spot) => page.Find($"[data-spot={spot}]");
    private string Message(IRenderedComponent<AdminUsers> page) => _messages.Current?.Text ?? string.Empty;
    private static Task Escape(IRenderedComponent<AdminUsers> page, string from) => page.InvokeAsync(() => page.Instance.OnEscapeAsync(from));
    private IReadOnlyList<object?> Last(string function) => _page.Invocations[function][^1].Arguments;

    private int Focused() => _page.Invocations["focus"].Count + _page.Invocations["focusForm"].Count;

    private static string PathOf(string action) =>
        action switch { "password" => "UpdatePassword", "role" => "UpdateUserRole", "gift" => "gift-codes", _ => "Delete" };

    private Task Press(IRenderedComponent<AdminUsers> page, string action)
    {
        return action switch
        {
            "password" => TypePassword(page, "Invented1234"),
            "role" => Action(page, "role-2").ClickAsync(new()),
            "gift" => page.Find(".fm-user-button").ClickAsync(new()),
            _ => ConfirmRemoval(),
        };

        async Task ConfirmRemoval()
        {
            var (dialogs, asked) = AskToRemove(page, 2);
            await DialogButton(dialogs, "Remove").ClickAsync(new());
            await asked;
        }
    }

    private static async Task TypePassword(IRenderedComponent<AdminUsers> page, string password)
    {
        await Action(page, "password-2").ClickAsync(new());
        page.Find(".fm-user-password input").Input(password);
        await page.Find(".fm-user-password").SubmitAsync();
    }

    // The press stays pending until the question is answered and the answer is saved.
    private (IRenderedComponent<MudDialogProvider> Dialogs, Task Pressed) AskToRemove(IRenderedComponent<AdminUsers> page, int id)
    {
        var dialogs = _context.Render<MudDialogProvider>();
        var pressed = Action(page, $"remove-{id}").ClickAsync(new());
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll(".mud-dialog")));
        return (dialogs, pressed);
    }

    private static IElement DialogButton(IRenderedComponent<MudDialogProvider> dialogs, string text) =>
        dialogs.FindAll("button").Single(x => x.TextContent.Trim() == text);

    /// <summary>Answers like the API. A part of the path selects a different answer.</summary>
    private sealed class Api : HttpMessageHandler
    {
        private readonly Dictionary<string, TaskCompletionSource> _held = [];
        private readonly HashSet<string> _lost = [];

        public List<UserDetails> Users { get; } = [];
        public List<string> Requests { get; } = [];
        public Dictionary<string, (HttpStatusCode Status, string? Body)> Answers { get; } = [];
        public string? Note { get; private set; }

        public void Fail(string path) => Answers[path] = (HttpStatusCode.Forbidden, "Details for nobody.");
        /// <summary>The API makes the change, but the answer never arrives.</summary>
        public void Lose(string path) => _lost.Add(path);
        public void Repair(string path)
        {
            Answers.Remove(path);
            _lost.Remove(path);
        }

        public TaskCompletionSource Hold(string path) => _held[path] = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add($"{request.Method} {path}");
            foreach (var (part, answer) in _held)
                if (path.Contains(part, StringComparison.Ordinal)) await answer.Task;
            if (_lost.Any(part => path.Contains(part, StringComparison.Ordinal))) throw new HttpRequestException("The answer was lost.");
            foreach (var (part, (status, body)) in Answers)
                if (path.Contains(part, StringComparison.Ordinal)) return new(status) { Content = new StringContent(body ?? string.Empty) };

            if (path.Contains("GetUsers", StringComparison.Ordinal)) return Json(Users);
            if (!path.EndsWith("/gift-codes", StringComparison.Ordinal)) return new(HttpStatusCode.OK);
            var code = await request.Content!.ReadFromJsonAsync<GenerateGiftCode>(JsonSerializerOptions.Web, cancellationToken);
            Note = code!.Note;
            return Json(new GeneratedGiftCode("CODE-1", new(1, "1", code.PricingLevel, code.Note, GiftCodeState.Active, _today, 1, null, null, null, null)));
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}