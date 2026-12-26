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
using FinanceManager.Tests.Unit.Components.Shared;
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
    private readonly List<string> _requests = [];
    private bool _fails;
    private readonly FakeDateTimeProvider _time = new(new DateTime(2026, 7, 15, 12, 0, 0));

    [Fact]
    public async Task CurrentMonth_ShowsWhatIsLeftToPayAndFoldsWhatIsCharged()
    {
        await using var context = CreateContext(Netflix(), Rent());

        var cut = RenderLoaded(context);

        Assert.Equal("67.00 PLN", Text(cut.Find(".fm-subtotal-amount")));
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
            Assert.Equal("0.00 PLN", Text(cut.Find(".fm-subtotal-amount")));
            // The selected day is empty now, so the list is back on the month instead of an empty day.
            Assert.Contains("Nothing left to pay this month.", cut.Markup);
        });
    }

    [Fact]
    public async Task DayWithChargedExpectedAndMutedPayments_FadesOnlyTheChargedOnesAndLeavesTheMutedOneOutOfItsTotal()
    {
        var today = new DateTime(2026, 7, 15);
        var charged = new RecurringTransactionResult("Charged", 10m) { PatternId = Guid.NewGuid(), Currency = "PLN", LastChargeDate = today, LastAmount = 10m, Charges = [new(today, 10m, "PLN")] };
        var expected = new RecurringTransactionResult("Expected", 5m) { PatternId = Guid.NewGuid(), Currency = "PLN", LastChargeDate = today.AddMonths(-1), LastAmount = 5m };
        var muted = new RecurringTransactionResult("Muted", 20m) { PatternId = Guid.NewGuid(), Currency = "PLN", LastChargeDate = today.AddMonths(-1), LastAmount = 20m, IsMuted = true };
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
    public async Task ConvertedSubscription_ShowsTheOriginalAmountInItsDetails()
    {
        var cloudbox = Netflix();
        cloudbox.Name = "Cloudbox";
        cloudbox.LastAmount = 41m;
        cloudbox.Original = new("USD", 10m, 10m);
        await using var context = CreateContext(cloudbox);
        var cut = RenderLoaded(context);

        await cut.Find(".fm-subpay-row").ClickAsync(new());

        Assert.Equal("41.00 PLN", Text(cut.Find(".fm-subpay-amount")));
        Assert.Equal("Original amount", Text(cut.FindAll(".fm-subpay-details dt")[^1]));
        Assert.Equal("10.00 USD", Text(cut.FindAll(".fm-subpay-details dd")[^1]));
        Assert.Empty(cut.FindAll("[data-testid=subscriptions-total-left-out]"));
    }

    [Fact]
    public async Task SubscriptionWithoutARate_KeepsItsCurrencyAndIsLeftOutOfEveryTotal()
    {
        var cloudbox = Netflix();
        cloudbox.Name = "Cloudbox";
        cloudbox.Currency = "USD";
        cloudbox.LastAmount = 100m;
        cloudbox.PreviousAmount = 90m;
        cloudbox.Charges = [];
        await using var context = CreateContext(Netflix(), cloudbox);
        var cut = RenderLoaded(context);

        Assert.Equal("67.00 PLN", Text(cut.Find(".fm-subtotal-amount")));
        Assert.Contains("USD: no exchange rate", Text(cut.Find("[data-testid=subscriptions-total-left-out]")));
        Assert.Contains("USD: no exchange rate", Text(cut.Find("[data-testid=subscriptions-summary-left-out]")));
        Assert.Equal("67.00 PLN", Text(cut.Find(".fm-subsummary dd")));
        Assert.Contains("29 Jul: Cloudbox, Netflix. 67.00 PLN + 100.00 USD, expected", CurrentSheet(cut).InnerHtml);

        await cut.FindAll(".mud-toggle-item").Single(x => Text(x) == "By amount").ClickAsync(new());

        // 100 USD cannot be compared with 67 PLN, so it goes last.
        Assert.Equal(["Netflix", "Cloudbox"], Names(cut));
        Assert.Equal(["67.00 PLN", "100.00 USD"], cut.FindAll(".fm-subpay-amount").Select(Text));
        Assert.Contains("+10.00 USD", cut.FindAll(".fm-subpay-increase").Select(Text));
        await cut.FindAll(".fm-subpay-row")[1].ClickAsync(new());
        Assert.Contains("804.00 USD", cut.Find(".fm-subpay-details").TextContent);
    }

    [Fact]
    public async Task Loading_AsksForThePreferredCurrency()
    {
        await using var context = CreateContext(Netflix());

        RenderLoaded(context);

        Assert.Equal([$"/api/RecurringTransactionDetector/Get/7?currencyId={DefaultCurrency.PLN.Id}&includeIncome=false"], _requests);
    }

    [Fact]
    public async Task LeavingWhileLoading_CancelsTheRequest()
    {
        var handler = new UnansweredHandler();
        await using var context = CreateContext();
        context.Services.AddSingleton(new RecurringTransactionDetectorHttpClient(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }));
        context.Render<SubscriptionsPage>();
        var token = await handler.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);

        // Called off a busy dispatcher, bUnit forgets the components before it detaches them, so nothing is disposed.
        await context.Renderer.Dispatcher.InvokeAsync(context.DisposeComponentsAsync);

        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task NoSubscriptions_ExplainsWhyAndLinksToTheImport()
    {
        await using var context = CreateContext();

        var state = RenderLoaded(context).Find("[data-testid=subscriptions-empty]");

        Assert.Equal("No subscriptions found yet", Text(state.QuerySelector(".fm-subempty-message h2")!));
        Assert.Equal("/Transactions/Import/cash", state.QuerySelector(".fm-subempty-message a")!.GetAttribute("href"));
        // The calendar behind the message is only a backdrop.
        Assert.True(state.QuerySelector(".fm-subempty-calendar")!.HasAttribute("inert"));
    }

    [Fact]
    public async Task OnlyMutedAndCancelledSubscriptions_OffersToShowThem()
    {
        var muted = Netflix();
        muted.IsMuted = true;
        var cancelled = Rent();
        cancelled.IsCancelled = true;
        await using var context = CreateContext(muted, cancelled);
        var cut = RenderLoaded(context);
        Assert.Contains("All your subscriptions are muted or cancelled", cut.Markup);

        await Button(cut, "Show muted and cancelled").ClickAsync(new());

        Assert.Empty(cut.FindAll("[data-testid=subscriptions-empty]"));
        Assert.Equal(["Netflix"], Names(cut));
    }

    [Fact]
    public async Task CadenceFilterThatHidesEverything_CanBeCleared()
    {
        await using var context = CreateContext(Netflix());
        var appBar = context.Render<SectionOutlet>(parameters => parameters.Add(x => x.SectionName, "page-actions"));
        var cut = RenderLoaded(context);

        await cut.InvokeAsync(() => appBar.FindComponent<SubscriptionsFilterMenu>().Instance.CadenceChanged.InvokeAsync(RecurringCadence.Weekly));
        Assert.Contains("No weekly subscriptions", cut.Markup);
        await Button(cut, "Show every cadence").ClickAsync(new());

        Assert.Equal(["Netflix"], Names(cut));
    }

    [Fact]
    public async Task FailedLoad_IsNotReportedAsHavingNoSubscriptionsAndCanBeRetried()
    {
        await using var context = CreateContext(Netflix());
        _fails = true;
        var cut = RenderLoaded(context);
        Assert.Contains("Couldn't load subscriptions", cut.Markup);
        Assert.DoesNotContain("No subscriptions found yet", cut.Markup);

        _fails = false;
        await Button(cut, "Try again").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Equal(["Netflix"], Names(cut)));
    }

    [Fact]
    public async Task DayWithManyPayments_ListsTheLargestAndCountsTheRestForEveryNumberThatCanFit()
    {
        var subscriptions = Enumerable.Range(1, 6).Select(amount =>
        {
            var subscription = Netflix();
            subscription.Name = $"Service {amount}";
            subscription.LastAmount = amount;
            return subscription;
        }).ToArray();
        subscriptions[5].Currency = "USD";
        await using var context = CreateContext(subscriptions);

        var day = Day(RenderLoaded(context), 29);

        Assert.Equal(["Service 6", "Service 5", "Service 4", "Service 3"], day.QuerySelectorAll(".fm-subcal-name").Select(Text));
        Assert.Equal(["6.00 USD", "5.00", "4.00", "3.00"], day.QuerySelectorAll(".fm-subcal-amount").Select(Text));
        Assert.Equal(["+5 more", "+4 more", "+3 more", "+2 more"], day.QuerySelectorAll(".fm-subcal-more").Select(Text));
        Assert.Contains("Service 1", day.GetAttribute("aria-label"));
    }

    private static RecurringTransactionResult Netflix() => new("Netflix", 67m)
    {
        PatternId = Guid.NewGuid(),
        Currency = "PLN",
        LastChargeDate = new DateTime(2026, 6, 29),
        NextExpectedChargeDate = new DateTime(2026, 7, 29),
        LastAmount = 67m,
        MonthlyCost = 67m,
        AnnualCost = 804m,
        Charges = [new(new DateTime(2026, 6, 29), 60m, "PLN")]
    };

    private static RecurringTransactionResult Rent() => new("Rent", 1_000m)
    {
        PatternId = Guid.NewGuid(),
        Currency = "PLN",
        LastChargeDate = new DateTime(2026, 7, 4),
        NextExpectedChargeDate = new DateTime(2026, 8, 4),
        LastAmount = 1_000m,
        MonthlyCost = 1_000m,
        AnnualCost = 12_000m,
        Charges = [new(new DateTime(2026, 6, 4), 1_000m, "PLN"), new(new DateTime(2026, 7, 4), 1_000m, "PLN")]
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
        context.AddStatusMessages();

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
            new HttpClient(new SubscriptionsHandler(subscriptions, _requests, () => _fails)) { BaseAddress = new Uri("http://localhost/") }));
        return context;
    }

    private sealed class UnansweredHandler : HttpMessageHandler
    {
        public TaskCompletionSource<CancellationToken> Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.TrySetResult(cancellationToken);
            return new TaskCompletionSource<HttpResponseMessage>().Task;
        }
    }

    private sealed class SubscriptionsHandler(RecurringTransactionResult[] subscriptions, List<string> requests, Func<bool> fails) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));

            requests.Add(request.RequestUri!.PathAndQuery);
            if (fails()) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(subscriptions) });
        }
    }
}