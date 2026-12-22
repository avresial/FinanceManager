using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.Labels.Components;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.Labels.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Labels.Components;

[Trait("Category", "Unit")]
public class SubscriptionsPageTests
{
    private readonly FakeDateTimeProvider _time = new(new DateTime(2026, 7, 15, 12, 0, 0));

    [Fact]
    public async Task CurrentMonth_ShowsWhatIsLeftToPayAndFoldsWhatIsCharged()
    {
        await using var context = CreateContext(Netflix(), Rent());

        var cut = RenderLoaded(context);

        Assert.Equal("67.00 PLN", Text(cut.Find(".fm-subcal-hero-amount")));
        Assert.Contains("still to pay in July, out of 1,067.00 PLN", cut.Markup);
        Assert.Equal(["Netflix"], Names(cut));

        await Button(cut, "1 already charged").ClickAsync(new());

        Assert.Equal(["Netflix", "Rent"], Names(cut));
    }

    [Fact]
    public async Task SelectingADay_NarrowsTheListUntilTheWholeMonthIsShownAgain()
    {
        await using var context = CreateContext(Netflix(), Rent());
        var cut = RenderLoaded(context);

        await Day(cut, 4).ClickAsync(new());

        Assert.Equal("true", Day(cut, 4).GetAttribute("aria-pressed"));
        Assert.Contains("4 July", cut.Markup);
        Assert.Equal(["Rent"], Names(cut));

        await Button(cut, "Show whole month").ClickAsync(new());

        Assert.Equal(["Netflix"], Names(cut));
    }

    [Fact]
    public async Task ChangingMonth_ShowsRealChargesBehindAndExpectedOnesAhead()
    {
        await using var context = CreateContext(Netflix(), Rent());
        var cut = RenderLoaded(context);

        await MonthButton(cut, "Previous month").ClickAsync(new());

        Assert.Contains("charged in June", cut.Markup);
        // Netflix was still 60 in June.
        Assert.Contains("29 Jun: Netflix. 60.00 PLN, charged", CurrentSheet(cut).InnerHtml);
        Assert.True(MonthButton(cut, "Previous month").HasAttribute("disabled"));

        await Button(cut, "Today").ClickAsync(new());
        await MonthButton(cut, "Next month").ClickAsync(new());

        Assert.Contains("due in August", cut.Markup);
        Assert.Contains("29 Aug: Netflix. 67.00 PLN, expected", CurrentSheet(cut).InnerHtml);
    }

    [Fact]
    public async Task TurningThePage_KeepsThePreviousMonthAwayFromAssistiveTechnology()
    {
        await using var context = CreateContext(Netflix());
        var cut = RenderLoaded(context);
        Assert.Empty(cut.FindAll(".fm-subcal-page--previous"));

        await MonthButton(cut, "Next month").ClickAsync(new());

        var previous = cut.Find(".fm-subcal-page--previous");
        Assert.True(previous.HasAttribute("inert"));
        Assert.Equal("true", previous.GetAttribute("aria-hidden"));
    }

    [Fact]
    public async Task MutingFromTheOpenedRow_RemovesItFromTheCalendarAndTheTotal()
    {
        await using var context = CreateContext(Netflix(), Rent());
        var cut = RenderLoaded(context);
        await Day(cut, 29).ClickAsync(new());
        await cut.Find(".fm-subpay-row").ClickAsync(new());
        Assert.Contains("Annual cost", cut.Markup);

        await Button(cut, "Mute").ClickAsync(new());

        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Netflix", cut.Markup);
            Assert.Equal("0.00 PLN", Text(cut.Find(".fm-subcal-hero-amount")));
            // The selected day is empty now, so the list is back on the month instead of an empty day.
            Assert.Contains("Nothing left to pay this month.", cut.Markup);
        });
    }

    [Fact]
    public async Task DayWithChargedExpectedAndMutedPayments_FadesOnlyTheChargedOnesAndLeavesTheMutedOneOutOfItsTotal()
    {
        var today = new DateTime(2026, 7, 15);
        var charged = new RecurringTransactionResult("Charged", 10m) { PatternId = Guid.NewGuid(), LastChargeDate = today, LastAmount = 10m, Charges = [new(today, 10m)] };
        var expected = new RecurringTransactionResult("Expected", 5m) { PatternId = Guid.NewGuid(), LastChargeDate = today.AddMonths(-1), LastAmount = 5m };
        var muted = new RecurringTransactionResult("Muted", 20m) { PatternId = Guid.NewGuid(), LastChargeDate = today.AddMonths(-1), LastAmount = 20m, IsMuted = true };
        await using var context = CreateContext(charged, expected, muted);
        var appBar = context.Render<SectionOutlet>(parameters => parameters.Add(x => x.SectionName, "page-actions"));
        var cut = RenderLoaded(context);

        await cut.InvokeAsync(() => appBar.FindComponent<SubscriptionsFilterMenu>().Instance.ShowInactiveChanged.InvokeAsync(true));

        var day = Day(cut, 15);
        Assert.Equal("15 Jul: Muted, Charged, Expected. 15.00 PLN, partly charged", day.GetAttribute("aria-label"));
        Assert.Equal("C", Text(Assert.Single(day.QuerySelectorAll(".fm-subcal-logo--charged"))));
    }

    [Fact]
    public async Task PageLeftOpenPastMidnight_MovesOnToTheNewDay()
    {
        await using var context = CreateContext(Netflix());
        var cut = RenderLoaded(context);
        _time.SetUtcNow(new DateTime(2026, 7, 30, 12, 0, 0));

        await MonthButton(cut, "Next month").ClickAsync(new());
        await Button(cut, "Today").ClickAsync(new());

        Assert.Equal("30", Text(CurrentSheet(cut).QuerySelector("[aria-current=date]")!));
        // The payment expected on the 29th was never charged, and past days hold recorded charges only.
        Assert.Empty(CurrentSheet(cut).QuerySelectorAll("button.fm-subcal-day"));
    }

    [Fact]
    public async Task FilterMenu_TellsAssistiveTechnologyWhatIsSelected()
    {
        await using var context = CreateContext();
        var popovers = context.Render<MudPopoverProvider>();
        var menu = context.Render<SubscriptionsFilterMenu>(parameters => parameters
            .Add(x => x.Cadences, [RecurringCadence.Weekly, RecurringCadence.Monthly])
            .Add(x => x.Cadence, RecurringCadence.Monthly));

        await menu.Find("button").ClickAsync(new());

        popovers.WaitForAssertion(() =>
        {
            Assert.Equal("Monthly", Text(Assert.Single(popovers.FindAll("[role=menuitemradio][aria-checked=true]"))));
            Assert.Equal("false", popovers.Find("[role=menuitemcheckbox]").GetAttribute("aria-checked"));
        });
    }

    [Fact]
    public async Task NoSubscriptions_ExplainsHowToGetSome()
    {
        await using var context = CreateContext();

        Assert.Contains("No subscriptions to show.", RenderLoaded(context).Markup);
    }

    private static RecurringTransactionResult Netflix() => new("Netflix", 67m)
    {
        PatternId = Guid.NewGuid(),
        LastChargeDate = new DateTime(2026, 6, 29),
        NextExpectedChargeDate = new DateTime(2026, 7, 29),
        LastAmount = 67m,
        MonthlyCost = 67m,
        AnnualCost = 804m,
        Charges = [new(new DateTime(2026, 6, 29), 60m)]
    };

    private static RecurringTransactionResult Rent() => new("Rent", 1_000m)
    {
        PatternId = Guid.NewGuid(),
        LastChargeDate = new DateTime(2026, 7, 4),
        NextExpectedChargeDate = new DateTime(2026, 8, 4),
        LastAmount = 1_000m,
        MonthlyCost = 1_000m,
        AnnualCost = 12_000m,
        Charges = [new(new DateTime(2026, 6, 4), 1_000m), new(new DateTime(2026, 7, 4), 1_000m)]
    };

    private static IRenderedComponent<SubscriptionsPage> RenderLoaded(BunitContext context)
    {
        var cut = context.Render<SubscriptionsPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("mud-skeleton", cut.Markup));
        return cut;
    }

    private static IElement CurrentSheet(IRenderedComponent<SubscriptionsPage> cut) =>
        cut.FindAll(".fm-subcal-page").Single(x => !x.ClassList.Contains("fm-subcal-page--previous"));

    private static IElement Day(IRenderedComponent<SubscriptionsPage> cut, int day) =>
        CurrentSheet(cut).QuerySelectorAll("button.fm-subcal-day").Single(x => Text(x.QuerySelector(".fm-subcal-badge")!) == day.ToString());

    private static IElement MonthButton(IRenderedComponent<SubscriptionsPage> cut, string label) =>
        CurrentSheet(cut).QuerySelector($"button[aria-label='{label}']")!;

    private static IElement Button(IRenderedComponent<SubscriptionsPage> cut, string text) =>
        cut.FindAll("button").Single(x => Text(x).StartsWith(text, StringComparison.Ordinal) && x.Closest("[inert]") is null);

    private static List<string> Names(IRenderedComponent<SubscriptionsPage> cut) => cut.FindAll(".fm-subpay-name").Select(Text).ToList();

    private static string Text(IElement element) => element.TextContent.Trim();

    private BunitContext CreateContext(params RecurringTransactionResult[] subscriptions)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();

        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession
        {
            UserId = 7,
            UserName = "guest",
            Password = string.Empty,
            UserRole = UserRole.User
        });
        context.Services.AddSingleton(login.Object);

        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.PLN);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton<IDateTimeProvider>(_time);
        context.Services.AddSingleton(new SubscriptionsSnapshotStore(new SnapshotRefreshCoordinator(
            new Mock<ISnapshotService>().Object, NullLogger<SnapshotRefreshCoordinator>.Instance)));
        context.Services.AddSingleton(new RecurringTransactionDetectorHttpClient(
            new HttpClient(new SubscriptionsHandler(subscriptions)) { BaseAddress = new Uri("http://localhost/") }));
        return context;
    }

    private sealed class SubscriptionsHandler(RecurringTransactionResult[] subscriptions) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(subscriptions) }
                : new HttpResponseMessage(HttpStatusCode.NoContent));
    }
}