using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Identity.Components;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Identity.Components;

[Trait("Category", "Unit")]
public class UserSettingsPageTests
{
    [Fact]
    public async Task ConnectedApps_EncodesTheNameAndOnlyDeletesAfterConfirmation()
    {
        await using var context = new BunitContext();
        var deletes = 0;
        var (page, _, _, _) = RenderPage(context, CreateUsers(), request =>
        {
            if (request.RequestUri?.AbsolutePath == "/api/connected-apps")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new[] { new { id = "grant", name = "<script>app</script>" } })
                };
            if (request.Method != HttpMethod.Delete || request.RequestUri?.AbsolutePath != "/api/connected-apps/grant")
                return null;
            return new HttpResponseMessage(++deletes == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
        });

        Assert.Empty(page.FindAll("#connected-apps script"));
        Assert.Contains("<script>app</script>", page.Find("#connected-apps").TextContent);
        Assert.Contains("unknown host", page.Find("#connected-apps").TextContent);
        page.Find("#connected-apps button").Click();
        page.Find("#connected-apps button").Click();
        Assert.Equal(0, deletes);
        page.Find("#connected-apps button").Click();
        page.Find("#connected-apps .confirm").Click();
        Assert.Single(page.FindAll("#connected-apps [role=alert]"));
        page.Find("#connected-apps .confirm").Click();
        Assert.Equal(2, deletes);
        Assert.Contains("No apps connected", page.Find("#connected-apps").TextContent);
    }

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public async Task ChangePassword_AsksForTwelveCharactersOfTheNewOneOnly(int length, bool accepted)
    {
        const string currentPassword = "old-8chr";
        var newPassword = new string('p', length);
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "invented.admin@example.test", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
        users.Setup(x => x.UpdatePassword(7, newPassword, currentPassword)).ReturnsAsync(true);
        await using var context = new BunitContext();
        var (page, _, _, _) = RenderPage(context, users);
        Assert.Empty(page.FindAll("#password input"));
        await page.Find("[aria-label='Change password']").ClickAsync(new MouseEventArgs());
        Assert.Contains("At least 12 characters", page.Find("#password").TextContent);

        await Input("Current password", currentPassword);
        await Input("New password", newPassword);
        var save = page.Find("[data-testid=save-password]");

        Assert.Equal(!accepted, save.HasAttribute("disabled"));
        if (accepted)
        {
            await page.Find("#password form").SubmitAsync();
            users.Verify(x => x.UpdatePassword(7, newPassword, currentPassword), Times.Once);
            await page.Find("[aria-label='Change password']").ClickAsync(new MouseEventArgs());
            Assert.All(page.FindAll("#password input"), input => Assert.True(string.IsNullOrEmpty(input.GetAttribute("value"))));
        }

        Task Input(string label, string value) => page.Find($"input[aria-label='{label}']").InputAsync(new() { Value = value });
    }

    [Fact]
    public async Task DeleteAccount_Refused_ShowsTheReasonAndStaysSignedIn()
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "invented.admin@example.test", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
        users.Setup(x => x.Delete(7)).ThrowsAsync(new AdministratorProtectedException("Invented reason."));
        await using var context = new BunitContext();
        var (page, login, messages, dialogs) = RenderPage(context, users);

        Assert.Empty(dialogs.FindAll("input"));
        await page.Find(".delete-account").ClickAsync(new MouseEventArgs());
        await dialogs.Find("input").InputAsync(new() { Value = "delete my account" });
        await dialogs.FindAll("button").Single(x => x.TextContent.Trim() == "Delete account").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal("Invented reason.", messages.Current?.Text));
        login.Verify(x => x.Logout(), Times.Never);
    }

    [Fact]
    public async Task Currency_CanRetryAndUndo()
    {
        var users = CreateUsers();
        var pln = DefaultCurrency.PLN;
        var usd = DefaultCurrency.USD;
        users.SetupSequence(x => x.UpdatePreferredCurrency(7, usd.Id)).ReturnsAsync(false).ReturnsAsync(true);
        users.Setup(x => x.UpdatePreferredCurrency(7, pln.Id)).ReturnsAsync(true);
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users);
        var settings = context.Services.GetRequiredService<UserSettingsService>();

        await page.Find("[aria-label$='Change currency']").ClickAsync(new MouseEventArgs());
        await Option(page, "USD").ClickAsync(new MouseEventArgs());
        Assert.Equal("Try again", messages.Current?.ActionName);
        Assert.Equal(pln.Id, settings.GetCurrency().Id);

        await messages.ActAsync(messages.Current!);
        Assert.Equal("Undo", messages.Current?.ActionName);
        Assert.Equal(usd.Id, settings.GetCurrency().Id);

        await messages.ActAsync(messages.Current!);
        Assert.Equal(pln.Id, settings.GetCurrency().Id);
        users.Verify(x => x.UpdatePreferredCurrency(7, pln.Id), Times.Once);
    }

    [Fact]
    public async Task Benchmark_FailedLoadKeepsTheSavedBenchmarkUntilItCanBeResolved()
    {
        var oldBenchmark = new InstrumentSearchResultDto(42, "FERN", "Demo Market", "PLN", "Fern Index");
        var newBenchmark = new InstrumentSearchResultDto(43, "FLORA", "Demo Market", "PLN", "Flora Index");
        var users = CreateUsers(oldBenchmark.ListingId);
        users.Setup(x => x.UpdatePreferredBenchmark(7, It.IsAny<long?>())).ReturnsAsync(true);
        var failed = false;
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users, request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/listings")) return Found(newBenchmark);
            if (request.RequestUri.AbsolutePath != "/api/investments/instruments/listings/42") return null;
            if (failed) return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(oldBenchmark) };
            failed = true;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });

        Assert.Contains("Unavailable", page.Find(".setting-rows").TextContent);
        Assert.Empty(page.FindAll("[aria-label*='Change benchmark']"));
        Assert.Equal("Try again", messages.Current?.ActionName);
        await messages.ActAsync(messages.Current!);

        await page.Find("[aria-label*='Change benchmark']").ClickAsync(new MouseEventArgs());
        await page.Find("[role=combobox]").InputAsync(new() { Value = "flo" });
        await Option(page, "FLORA").ClickAsync(new MouseEventArgs());
        Assert.Equal("Undo", messages.Current?.ActionName);
        await messages.ActAsync(messages.Current!);

        users.Verify(x => x.UpdatePreferredBenchmark(7, oldBenchmark.ListingId), Times.Once);
        users.Verify(x => x.UpdatePreferredBenchmark(7, null), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AiApps_DisplaysTheAddressWhenEnabled(bool enabled)
    {
        var users = CreateUsers();
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users, request =>
            !enabled && request.RequestUri?.AbsolutePath == "/.well-known/mcp.json"
                ? new HttpResponseMessage(HttpStatusCode.NotFound) : null);

        Assert.Equal("/connect/mcp", page.Find(".ai-address a").GetAttribute("href"));
        Assert.Null(messages.Current);
        if (!enabled)
        {
            Assert.Contains("Not enabled", page.Find(".ai-address").TextContent);
            Assert.Empty(page.FindAll(".ai-address button"));
            return;
        }

        Assert.Contains("https://finance.example.test/mcp", page.Find(".ai-address").TextContent);
        await page.Find(".ai-address button").ClickAsync(new MouseEventArgs());
        Assert.Equal("https://finance.example.test/mcp", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);
        Assert.Equal("Address copied.", messages.Current?.Text);
    }

    [Fact]
    public async Task LoadRetry_ReloadsEveryUnavailablePart()
    {
        var requests = new Dictionary<string, int>();
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, CreateUsers(), request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return requests.TryAdd(path, 1) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        });

        Assert.Empty(page.FindAll("[aria-label$='Change currency'], .ai-address button"));
        Assert.Equal("Try again", messages.Current?.ActionName);
        await messages.ActAsync(messages.Current!);

        Assert.Single(page.FindAll("[aria-label$='Change currency']"));
        Assert.Single(page.FindAll(".ai-address button"));
        Assert.Null(messages.Current);
    }

    [Fact]
    public async Task Currency_IgnoresLateSaveAfterSignOut()
    {
        var users = CreateUsers();
        var usd = DefaultCurrency.USD;
        var pending = new TaskCompletionSource<bool>();
        users.Setup(x => x.UpdatePreferredCurrency(7, usd.Id)).Returns(pending.Task);
        await using var context = new BunitContext();
        var (page, login, messages, _) = RenderPage(context, users);
        await page.Find("[aria-label$='Change currency']").ClickAsync(new MouseEventArgs());
        var save = Option(page, "USD").ClickAsync(new MouseEventArgs());

        // The same user signs in again before the answer, so comparing the user alone would not be enough.
        login.Raise(x => x.LogginStateChanged += null, false);
        await context.DisposeComponentsAsync();
        pending.SetResult(true);
        await save;

        Assert.Null(messages.Current);
        Assert.Equal(DefaultCurrency.PLN.Id, context.Services.GetRequiredService<UserSettingsService>().GetCurrency().Id);
    }

    [Theory]
    [InlineData(7, "saved", true)]
    [InlineData(7, "refused", false)]
    [InlineData(7, "failed", false)]
    [InlineData(null, "saved", false)]
    [InlineData(8, "saved", false)]
    public async Task Preferences_SavedAfterThePageIsLeftReachOtherPagesOnlyForTheSameUser(int? userIdAtAnswer, string answer, bool isShared)
    {
        var oldBenchmark = new InstrumentSearchResultDto(42, "FERN", "Demo Market", "PLN", "Fern Index");
        foreach (var isCurrency in new[] { true, false })
        {
            var pending = new TaskCompletionSource<bool>();
            var users = CreateUsers(oldBenchmark.ListingId);
            users.Setup(x => x.UpdatePreferredCurrency(7, DefaultCurrency.USD.Id)).Returns(pending.Task);
            users.Setup(x => x.UpdatePreferredBenchmark(7, null)).Returns(pending.Task);
            await using var context = new BunitContext();
            var (page, login, messages, _) = RenderPage(context, users, request => request.RequestUri!.AbsolutePath.EndsWith("/42")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(oldBenchmark) } : null);
            var settings = context.Services.GetRequiredService<UserSettingsService>();
            Assert.Equal(oldBenchmark, await settings.GetBenchmarkAsync());
            await page.Find($"[aria-label*='Change {(isCurrency ? "currency" : "benchmark")}']").ClickAsync(new MouseEventArgs());
            var save = Option(page, isCurrency ? "USD" : "Polish inflation").ClickAsync(new MouseEventArgs());

            await context.DisposeComponentsAsync();
            login.Setup(x => x.GetLoggedUser()).ReturnsAsync(userIdAtAnswer is int userId
                ? new UserSession { UserId = userId, UserName = "demo@example.test", UserRole = UserRole.User, Password = string.Empty } : null);
            if (answer == "failed") pending.SetException(new HttpRequestException());
            else pending.SetResult(answer == "saved");
            await save;

            Assert.Null(messages.Current);
            Assert.Equal(isCurrency && isShared ? DefaultCurrency.USD.Id : DefaultCurrency.PLN.Id, settings.GetCurrency().Id);
            Assert.Equal(!isCurrency && isShared ? null : oldBenchmark, await settings.GetBenchmarkAsync());
        }
    }

    [Fact]
    public async Task Password_AnnouncesRefusalBesideTheFieldAndClearsOnCancel()
    {
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, CreateUsers());
        await page.Find("[aria-label='Change password']").ClickAsync(new MouseEventArgs());
        var firstFocus = Assert.Single(context.JSInterop.Invocations["Blazor._internal.domWrapper.focus"]);
        await page.Find("input[autocomplete=current-password]").InputAsync(new() { Value = "demo-current" });
        await page.Find("input[autocomplete=new-password]").InputAsync(new() { Value = "demonewpassword" });
        await page.Find("#password form").SubmitAsync();

        var current = page.Find("input[autocomplete=current-password]");
        Assert.Equal("true", current.GetAttribute("aria-invalid"));
        Assert.Contains("Check your current password", page.Find($"#{current.GetAttribute("aria-describedby")}[aria-live=polite]").TextContent);
        Assert.Null(messages.Current);

        await page.Find("#password form").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" });
        var restoredFocus = context.JSInterop.Invocations["Blazor._internal.domWrapper.focus"].Last();
        Assert.NotEqual(firstFocus.Arguments[0], restoredFocus.Arguments[0]);
        await page.Find("[aria-label='Change password']").ClickAsync(new MouseEventArgs());
        Assert.All(page.FindAll("#password input"), input => Assert.True(string.IsNullOrEmpty(input.GetAttribute("value"))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GiftCode_RefreshesPlanOnSuccessOrAnnouncesRefusalBesideInput(bool accepted)
    {
        var users = CreateUsers();
        var upgraded = new User { UserId = 7, Login = "demo@example.test", CreationDate = DateTime.UnixEpoch };
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users, request =>
        {
            if (request.RequestUri?.AbsolutePath != "/api/gift-codes/redeem") return null;
            if (accepted)
            {
                users.Setup(x => x.GetUser(7)).ReturnsAsync(upgraded);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create("Invented refusal") };
        });
        await page.Find("[aria-label='Enter a gift code']").ClickAsync(new MouseEventArgs());
        await page.Find("input[aria-label='Gift code']").InputAsync(new() { Value = "DEMO-CODE" });
        await page.Find(".gift-code").SubmitAsync();

        if (accepted)
        {
            users.Verify(x => x.NotifyUserChanged(upgraded), Times.Once);
            Assert.Contains("Gift code redeemed", messages.Current?.Text);
            await page.Find("[aria-label='Enter a gift code']").ClickAsync(new MouseEventArgs());
            Assert.True(string.IsNullOrEmpty(page.Find("input[aria-label='Gift code']").GetAttribute("value")));
        }
        else
        {
            Assert.Null(messages.Current);
            Assert.Equal("true", page.Find("input[aria-label='Gift code']").GetAttribute("aria-invalid"));
            Assert.Contains("Invented refusal", page.Find("#gift-feedback[aria-live=polite]").TextContent);
        }
    }

    [Fact]
    public async Task NewPassword_TellsTheRuleOnceTheFieldIsLeftAndForgetsItWhileTyping()
    {
        await using var context = new BunitContext();
        var (page, _, _, _) = RenderPage(context, CreateUsers());
        await page.Find("[aria-label='Change password']").ClickAsync(new MouseEventArgs());
        await page.Find("input[aria-label='New password']").InputAsync(new() { Value = "short" });
        Assert.Equal("false", page.Find("input[aria-label='New password']").GetAttribute("aria-invalid"));

        await page.Find("input[aria-label='New password']").ChangeAsync(new() { Value = "short" });
        Assert.Equal("true", page.Find("input[aria-label='New password']").GetAttribute("aria-invalid"));
        Assert.Equal("false", page.Find("input[aria-label='Current password']").GetAttribute("aria-invalid"));
        Assert.Contains("Use 12 to 128 characters", page.Find("#password-feedback").TextContent);

        await page.Find("input[aria-label='New password']").InputAsync(new() { Value = "shorter" });
        Assert.Equal("false", page.Find("input[aria-label='New password']").GetAttribute("aria-invalid"));
    }

    [Fact]
    public async Task Picker_OpensWithItsListAndTakesAChoiceFromTheKeyboard()
    {
        var users = CreateUsers();
        users.Setup(x => x.UpdatePreferredCurrency(7, DefaultCurrency.USD.Id)).ReturnsAsync(true);
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users);
        await page.Find("[aria-label$='Change currency']").ClickAsync(new MouseEventArgs());
        Assert.Equal(["PLN", "USD"], page.FindAll("[role=option] span").Select(option => option.TextContent));
        Assert.Equal("true", Option(page, "PLN").GetAttribute("aria-selected"));

        // Nothing is chosen yet, so an Enter that also opened the list changes nothing.
        await Press("Enter");
        Assert.NotEmpty(page.FindAll("[role=option]"));

        await Press("ArrowDown");
        await Press("ArrowDown");
        Assert.Equal(Option(page, "USD").Id, page.Find("[role=combobox]").GetAttribute("aria-activedescendant"));
        await Press("Enter");

        Assert.Empty(page.FindAll("[role=combobox]"));
        Assert.Equal("Amounts are now in USD.", messages.Current?.Text);

        Task Press(string key) => page.Find("[role=combobox]").KeyDownAsync(new KeyboardEventArgs { Key = key });
    }

    [Theory]
    [InlineData("Escape", true)]
    [InlineData("Tab", false)]
    public async Task Picker_LeavesWithoutAChoice(string key, bool focusReturns)
    {
        var users = CreateUsers();
        await using var context = new BunitContext();
        var (page, _, _, _) = RenderPage(context, users);
        await page.Find("[aria-label$='Change currency']").ClickAsync(new MouseEventArgs());
        await page.Find("[role=combobox]").KeyDownAsync(new KeyboardEventArgs { Key = key });

        Assert.Empty(page.FindAll("[role=combobox]"));
        Assert.Equal(focusReturns ? 2 : 1, context.JSInterop.Invocations["Blazor._internal.domWrapper.focus"].Count);
        users.Verify(x => x.UpdatePreferredCurrency(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Theory]
    [InlineData("PLN")]
    [InlineData("USD")]
    public async Task Picker_ClosesAtOnceWhenAnOptionIsClicked(string choice)
    {
        var users = CreateUsers();
        var pending = new TaskCompletionSource<bool>();
        users.Setup(x => x.UpdatePreferredCurrency(7, DefaultCurrency.USD.Id)).Returns(pending.Task);
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users);
        await page.Find("[aria-label$='Change currency']").ClickAsync(new MouseEventArgs());
        var click = Option(page, choice).ClickAsync(new MouseEventArgs());

        Assert.Empty(page.FindAll("[role=combobox]"));
        Assert.Equal(choice == "USD", page.Find("[aria-label='Change password']").HasAttribute("disabled"));
        Assert.Equal(choice == "USD", page.Find(".delete-account").HasAttribute("disabled"));
        pending.SetResult(true);
        await click;
        Assert.False(page.Find(".delete-account").HasAttribute("disabled"));
        Assert.StartsWith($"Currency: {choice}", page.Find("[aria-label$='Change currency']").GetAttribute("aria-label"));
        Assert.Equal(choice == "USD" ? "Amounts are now in USD." : null, messages.Current?.Text);
    }

    [Fact]
    public async Task Password_FailureIsToldInTheStatusBarAndCanBeRetried()
    {
        var users = CreateUsers();
        var retry = new TaskCompletionSource<bool>();
        users.SetupSequence(x => x.UpdatePassword(7, "demo new password", "demo"))
            .ThrowsAsync(new HttpRequestException()).Returns(retry.Task);
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users);
        await page.Find("[aria-label='Change password']").ClickAsync(new MouseEventArgs());
        await page.Find("input[aria-label='Current password']").InputAsync(new() { Value = "demo" });
        await page.Find("input[aria-label='New password']").InputAsync(new() { Value = "demo new password" });
        await page.Find("#password form").SubmitAsync();
        Assert.Equal("false", page.Find("input[aria-label='Current password']").GetAttribute("aria-invalid"));
        Assert.Equal("Try again", messages.Current?.ActionName);

        var acting = page.InvokeAsync(() => messages.ActAsync(messages.Current!));
        Assert.Equal("Saving…", page.Find("[data-testid=save-password]").TextContent);
        retry.SetResult(true);
        await acting;
        Assert.Equal("Password changed.", messages.Current?.Text);
        Assert.Empty(page.FindAll("#password form"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GiftCode_FailureCanBeRetriedWithoutTypingAgain(bool redeemed)
    {
        var users = CreateUsers();
        var user = new User { UserId = 7, Login = "demo@example.test", CreationDate = DateTime.UnixEpoch };
        var sent = 0;
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users, request =>
        {
            if (request.RequestUri?.AbsolutePath != "/api/gift-codes/redeem") return null;
            sent++;
            if (redeemed) users.SetupSequence(x => x.GetUser(7)).ReturnsAsync((User?)null).ReturnsAsync(user);
            return new HttpResponseMessage(redeemed || sent > 1 ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable);
        });
        await page.Find("[aria-label='Enter a gift code']").ClickAsync(new MouseEventArgs());
        await page.Find("input[aria-label='Gift code']").InputAsync(new() { Value = "DEMO-CODE" });
        await page.Find(".gift-code").SubmitAsync();
        Assert.Equal("DEMO-CODE", page.Find("input[aria-label='Gift code']").GetAttribute("value"));
        Assert.Equal("Try again", messages.Current?.ActionName);

        await page.InvokeAsync(() => messages.ActAsync(messages.Current!));

        Assert.Equal(redeemed ? 1 : 2, sent);
        Assert.Empty(page.FindAll(".gift-code"));
        users.Verify(x => x.NotifyUserChanged(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    public async Task Currency_IsBroughtUpToDateWhenSettingsOpen()
    {
        var users = CreateUsers();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "demo@example.test", CreationDate = DateTime.UnixEpoch, PreferredCurrencyId = DefaultCurrency.USD.Id });
        await using var context = new BunitContext();
        RenderPage(context, users);

        Assert.Equal(DefaultCurrency.USD.Id, context.Services.GetRequiredService<UserSettingsService>().GetCurrency().Id);
    }

    [Fact]
    public async Task DeleteAccount_IgnoresALateAnswerAfterSignOut()
    {
        var users = CreateUsers();
        var pending = new TaskCompletionSource<bool>();
        users.Setup(x => x.Delete(7)).Returns(pending.Task);
        await using var context = new BunitContext();
        var (page, login, messages, dialogs) = RenderPage(context, users);
        await page.Find(".delete-account").ClickAsync(new MouseEventArgs());
        await dialogs.Find("input").InputAsync(new() { Value = "delete my account" });
        var deleting = dialogs.FindAll("button").Single(x => x.TextContent.Trim() == "Delete account").ClickAsync(new MouseEventArgs());
        login.Raise(x => x.LogginStateChanged += null, false);
        pending.SetResult(false);
        await deleting;

        Assert.Null(messages.Current);
    }

    [Theory]
    [InlineData(7, true, 1, false)]
    [InlineData(7, false, 0, true)]
    [InlineData(8, true, 0, false)]
    [InlineData(null, true, 0, false)]
    public async Task DeleteAccount_AnsweredAfterThePageIsLeftActsOnlyForTheSameUser(int? userIdAtAnswer, bool isDeleted, int logouts, bool isTold)
    {
        var users = CreateUsers();
        var pending = new TaskCompletionSource<bool>();
        users.Setup(x => x.Delete(7)).Returns(pending.Task);
        await using var context = new BunitContext();
        var (page, login, messages, dialogs) = RenderPage(context, users);
        await page.Find(".delete-account").ClickAsync(new MouseEventArgs());
        await dialogs.Find("input").InputAsync(new() { Value = "delete my account" });
        var deleting = dialogs.FindAll("button").Single(x => x.TextContent.Trim() == "Delete account").ClickAsync(new MouseEventArgs());

        page.Instance.Dispose();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(userIdAtAnswer is int userId
            ? new UserSession { UserId = userId, UserName = "demo@example.test", UserRole = UserRole.User, Password = string.Empty } : null);
        pending.SetResult(isDeleted);
        await deleting;

        login.Verify(x => x.Logout(), Times.Exactly(logouts));
        Assert.Equal(isTold ? "Could not delete the account." : null, messages.Current?.Text);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task GiftCode_RefusedOnASecondAttemptShowsThePlanTheFirstMayHaveBrought(bool fromMessage, bool isOnlyPlanLost)
    {
        var users = CreateUsers();
        var upgraded = new User { UserId = 7, Login = "demo@example.test", CreationDate = DateTime.UnixEpoch };
        var sent = 0;
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users, request =>
        {
            if (request.RequestUri?.AbsolutePath != "/api/gift-codes/redeem") return null;
            users.Setup(x => x.GetUser(7)).ReturnsAsync(sent == 0 && isOnlyPlanLost ? null : upgraded);
            return ++sent == 1 ? isOnlyPlanLost ? new HttpResponseMessage(HttpStatusCode.OK) : throw new HttpRequestException()
                : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create("Invented refusal") };
        });
        await page.Find("[aria-label='Enter a gift code']").ClickAsync(new MouseEventArgs());
        await page.Find("input[aria-label='Gift code']").InputAsync(new() { Value = "DEMO-CODE" });
        await page.Find(".gift-code").SubmitAsync();
        users.Verify(x => x.NotifyUserChanged(It.IsAny<User>()), Times.Never);

        if (fromMessage) await page.InvokeAsync(() => messages.ActAsync(messages.Current!));
        else await page.Find(".gift-code").SubmitAsync();

        Assert.Contains("Invented refusal", page.Find("#gift-feedback").TextContent);
        users.Verify(x => x.NotifyUserChanged(upgraded), Times.Once);
    }

    [Fact]
    public async Task GiftCode_IgnoresALatePlanAfterSignOut()
    {
        var users = CreateUsers();
        var plan = new TaskCompletionSource<User?>();
        await using var context = new BunitContext();
        var (page, login, messages, _) = RenderPage(context, users, request =>
        {
            if (request.RequestUri?.AbsolutePath != "/api/gift-codes/redeem") return null;
            users.Setup(x => x.GetUser(7)).Returns(plan.Task);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await page.Find("[aria-label='Enter a gift code']").ClickAsync(new MouseEventArgs());
        await page.Find("input[aria-label='Gift code']").InputAsync(new() { Value = "DEMO-CODE" });
        var redeeming = page.Find(".gift-code").SubmitAsync();
        login.Raise(x => x.LogginStateChanged += null, false);
        plan.SetResult(new User { UserId = 7, Login = "demo@example.test", CreationDate = DateTime.UnixEpoch });
        await redeeming;

        Assert.Null(messages.Current);
        users.Verify(x => x.NotifyUserChanged(It.IsAny<User>()), Times.Never);
    }

    [Fact]
    public async Task Benchmark_IgnoresALateLoadAfterThePageIsLeft()
    {
        var late = new TaskCompletionSource<HttpResponseMessage>();
        var users = CreateUsers(42);
        await using var context = new BunitContext();
        RenderPage(context, users, slow: request => request.RequestUri!.AbsolutePath.EndsWith("/42") ? late.Task : null);
        var settings = context.Services.GetRequiredService<UserSettingsService>();
        var chosenSince = new InstrumentSearchResultDto(43, "FLORA", "Demo Market", "PLN", "Flora Index");
        settings.SetBenchmark(chosenSince);
        await context.DisposeComponentsAsync();
        late.SetResult(new(HttpStatusCode.OK) { Content = JsonContent.Create(new InstrumentSearchResultDto(42, "FERN", "Demo Market", "PLN", "Fern Index")) });
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(chosenSince, await settings.GetBenchmarkAsync());
    }

    [Fact]
    public async Task Benchmark_OffersTheDefaultFirstAndRetriesAFailedSearch()
    {
        var benchmark = new InstrumentSearchResultDto(43, "FLORA", "Demo Market", "PLN", "Flora Index");
        var fails = true;
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, CreateUsers(), request =>
            !request.RequestUri!.AbsolutePath.EndsWith("/listings") ? null
                : fails ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Found(benchmark));
        await page.Find("[aria-label*='Change benchmark']").ClickAsync(new MouseEventArgs());
        Assert.Equal("Polish inflation", Assert.Single(page.FindAll("[role=option] span")).TextContent);

        await page.Find("[role=combobox]").InputAsync(new() { Value = "flo" });
        Assert.Equal("Could not search for benchmarks.", messages.Current?.Text);
        Assert.DoesNotContain("Nothing found", page.Markup);

        fails = false;
        await messages.ActAsync(messages.Current!);
        Assert.NotNull(Option(page, "FLORA"));
        Assert.Null(messages.Current);
    }

    [Fact]
    public async Task DeleteAccount_ClosesOnEscapeOnlyWhileIdleAndDeletesOnce()
    {
        var users = CreateUsers();
        var pending = new TaskCompletionSource<bool>();
        users.Setup(x => x.Delete(7)).Returns(pending.Task);
        await using var context = new BunitContext();
        var (page, login, _, dialogs) = RenderPage(context, users);
        await page.Find(".delete-account").ClickAsync(new MouseEventArgs());
        var question = (IMudDialogInstance)dialogs.FindComponent<MudDialogContainer>().Instance;
        Assert.True(question.Options.CloseOnEscapeKey);

        await dialogs.Find("input").InputAsync(new() { Value = "delete my account" });
        var callback = dialogs.FindComponents<MudButton>().Single(button => button.Instance.Color == Color.Error).Instance.OnClick;
        var first = page.InvokeAsync(() => callback.InvokeAsync(new MouseEventArgs()));
        await page.InvokeAsync(() => callback.InvokeAsync(new MouseEventArgs()));
        Assert.False(question.Options.CloseOnEscapeKey);
        users.Verify(x => x.Delete(7), Times.Once);

        pending.SetResult(true);
        await first;
        login.Verify(x => x.Logout(), Times.Once);
        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll("input")));
    }

    private static IElement Option(IRenderedComponent<UserSettingsPage> page, string text) =>
        page.FindAll("[role=option]").Single(option => option.QuerySelector("span")!.TextContent == text);

    private static HttpResponseMessage Found(params InstrumentSearchResultDto[] benchmarks) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(benchmarks) };

    private static Mock<IUserService> CreateUsers(long? benchmarkId = null)
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User
        {
            UserId = 7,
            Login = "demo@example.test",
            CreationDate = DateTime.UnixEpoch,
            PreferredCurrencyId = DefaultCurrency.PLN.Id,
            PreferredBenchmarkListingId = benchmarkId
        });
        return users;
    }

    private static (IRenderedComponent<UserSettingsPage> Page, Mock<ILoginService> Login, StatusMessages Messages, IRenderedComponent<MudDialogProvider> Dialogs) RenderPage(
        BunitContext context, Mock<IUserService> users, Func<HttpRequestMessage, HttpResponseMessage?>? respond = null,
        Func<HttpRequestMessage, Task<HttpResponseMessage>?>? slow = null)
    {
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 7, UserName = "invented.admin@example.test", UserRole = UserRole.Admin, Password = string.Empty });
        users.Setup(x => x.GetRecordCapacity(7)).ReturnsAsync(new RecordCapacity { TotalCapacity = 10_000 });
        var http = new HttpClient(new SettingsHandler(respond, slow)) { BaseAddress = new("http://localhost/") };
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var messages = context.AddStatusMessages();
        context.Services.AddSingleton(http);
        context.Services.AddSingleton(new UserHttpClient(http));
        context.Services.AddSingleton(users.Object);
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new InstrumentSearchHttpClient(http));
        context.Services.AddSingleton(new GiftCodeHttpClient(http));
        context.Services.AddSingleton<UserSettingsService>();
        context.Render<MudPopoverProvider>();
        var dialogs = context.Render<MudDialogProvider>();
        return (context.Render<UserSettingsPage>(), login, messages, dialogs);
    }

    private sealed class SettingsHandler(Func<HttpRequestMessage, HttpResponseMessage?>? respond, Func<HttpRequestMessage, Task<HttpResponseMessage>?>? slow) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return slow?.Invoke(request) ?? Task.FromResult(respond?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri?.AbsolutePath == "/api/connected-apps"
                    ? JsonContent.Create(Array.Empty<object>())
                    : request.RequestUri?.AbsolutePath == "/.well-known/mcp.json"
                    ? JsonContent.Create(new { mcp_endpoint = "https://finance.example.test/mcp" })
                    : JsonContent.Create(new List<Currency> { DefaultCurrency.PLN, DefaultCurrency.USD })
            });
        }
    }
}