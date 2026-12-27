using Blazored.LocalStorage;
using Bunit;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.App.Components;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.App.Components;

[Trait("Category", "Unit")]
public sealed class LandingPageTests : BunitContext
{
    private readonly Mock<ILoginService> _login = new();

    public LandingPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLogging();
        var storage = new Mock<ILocalStorageService>();
        storage.Setup(service => service.ContainKeyAsync("isThisFirstVisit", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        Services.AddSingleton(storage.Object);
        Services.AddSingleton(_login.Object);
        Services.AddSingleton(new NewVisitorsHttpClient(new HttpClient(), NullLogger<NewVisitorsHttpClient>.Instance));
    }

    [Fact]
    public void Hero_NamesThePurposeAndOffersTheDemoFirst()
    {
        var page = Render<LandingPage>();

        Assert.Equal("Track spending and investments", page.Find("h1").TextContent);
        Assert.Equal(["Try the demo", "Create account"], page.FindAll(".landing-actions > *").Select(action => action.TextContent.Trim()));
        Assert.Equal("register", page.Find("[data-testid=landing-register]").GetAttribute("href"));
        Assert.Equal("login", page.Find(".landing-sign-in").GetAttribute("href"));
    }

    [Fact]
    public void Sample_IsHiddenFromScreenReadersAndCannotTakeTheFocus()
    {
        var sample = Render<LandingPage>().Find("[data-testid=landing-sample]");

        Assert.Equal("true", sample.GetAttribute("aria-hidden"));
        Assert.Contains("Example", sample.TextContent);
        Assert.Empty(sample.QuerySelectorAll("a, button, input, select, textarea, [tabindex]"));
    }

    [Fact]
    public void Plans_ShowTheTransactionLimitAndPriceOfEachPlan()
    {
        var plans = Render<LandingPage>().FindAll(".landing-plans li")
            .Select(plan => string.Join('|', plan.Children.Select(part => part.TextContent)));

        Assert.Equal(
            ["Beginner|1,000 transactions|Free", "Starter|10,000 transactions|Gift code", "Professional|100,000 transactions|Gift code"],
            plans);
    }

    [Fact]
    public async Task Demo_SignsInOnceAsGuestAndOpensTheApp()
    {
        var signIn = new TaskCompletionSource<LoginResult>();
        _login.Setup(service => service.Login("Guest", "GuestPassword")).Returns(signIn.Task);
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("landingpage");
        var page = Render<LandingPage>();

        var click = page.Find("[data-testid=landing-demo]").ClickAsync();

        var button = page.Find("[data-testid=landing-demo]");
        Assert.True(button.HasAttribute("disabled"));
        Assert.Equal("true", button.GetAttribute("aria-busy"));
        // The same words while it opens, so the button keeps its size.
        Assert.Equal("Try the demo", button.TextContent);

        var secondClick = button.ClickAsync();
        signIn.SetResult(LoginResult.Success());
        await Task.WhenAll(click, secondClick);

        _login.Verify(service => service.Login("Guest", "GuestPassword"), Times.Once);
        Assert.Equal(navigation.BaseUri, navigation.Uri);
    }

    [Fact]
    public async Task Demo_WhenRefused_ShowsWhenToTryAgainAndStaysOnThePage()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddLogging();
        var storage = new Mock<ILocalStorageService>();
        storage.Setup(service => service.ContainKeyAsync("isThisFirstVisit", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        context.Services.AddSingleton(storage.Object);
        var login = new Mock<ILoginService>();
        login.Setup(service => service.Login("Guest", It.IsAny<string>()))
            .ReturnsAsync(LoginResult.DemoUnavailable(TimeSpan.FromMinutes(7)));
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(new NewVisitorsHttpClient(new HttpClient(), NullLogger<NewVisitorsHttpClient>.Instance));
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("landingpage");
        var cut = context.Render<LandingPage>();

        await cut.Find("[data-testid=landing-demo]").ClickAsync();

        Assert.Equal("The demo is busy right now. Please try again in about 7 minutes.",
            cut.Find("[data-testid=landing-demo-error]").TextContent.Trim());
        Assert.Equal(navigation.BaseUri + "landingpage", navigation.Uri);
    }
}