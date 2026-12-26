using Bunit;
using FinanceManager.Components.Features.Dashboard.Components.Cards;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Cards;

[Trait("Category", "Unit")]
public class RecurringTransactionDetectorCardTests
{
    private const string _snapshotKey = "recurring-transactions:v4:1:USD";

    private readonly Mock<ISnapshotService> _snapshots = new();
    private readonly SubscriptionsHandler _handler = new();
    private readonly FakeDateTimeProvider _time = new(new DateTime(2026, 7, 15, 12, 0, 0));

    [Fact]
    public async Task MutedCancelledAndIncome_AreLeftOutOfTheRowsAndTheTotal()
    {
        var muted = Pattern("Muted");
        muted.IsMuted = true;
        var cancelled = Pattern("Cancelled");
        cancelled.IsCancelled = true;
        var income = Pattern("Salary");
        income.IsIncome = true;
        _handler.Subscriptions = [Pattern("Netflix"), muted, cancelled, income];
        await using var context = CreateContext();

        var cut = context.Render<RecurringTransactionDetectorCard>();

        cut.WaitForAssertion(() => Assert.Equal(["Netflix"], Names(cut)));
        Assert.Equal("49.00 USD", cut.Find(".fm-subtotal-amount").TextContent.Trim());
    }

    [Fact]
    public async Task TheStoredSnapshot_DropsChargesFromBeforeThisMonth()
    {
        var pattern = Pattern("Veg box");
        pattern.Charges = [new(new DateTime(2026, 6, 30), 40m, "USD"), new(new DateTime(2026, 7, 1), 41m, "USD"), new(new DateTime(2026, 7, 8), 42m, "USD")];
        pattern.Entries = [new(1), new(2), new(3)];
        _handler.Subscriptions = [pattern];
        RecurringTransactionsSnapshot? stored = null;
        _snapshots.Setup(x => x.SetAsync(_snapshotKey, It.IsAny<RecurringTransactionsSnapshot>()))
            .Callback((string _, RecurringTransactionsSnapshot snapshot) => stored = snapshot)
            .Returns(Task.CompletedTask);
        await using var context = CreateContext();

        var cut = context.Render<RecurringTransactionDetectorCard>();

        cut.WaitForAssertion(() => Assert.NotNull(stored));
        var item = Assert.Single(stored!.Data);
        Assert.Equal([41m, 42m], item.Charges.Select(x => x.Amount));
        Assert.Empty(item.Entries);
    }

    [Fact]
    public async Task AChargeAlreadyDatedNextMonth_IsInTheTotalPaintedAfterTheMonthTurns()
    {
        // The server is a day ahead of a browser behind UTC, so it can return a charge from the browser's tomorrow.
        _time.SetUtcNow(new DateTime(2026, 7, 31, 12, 0, 0));
        var pattern = Pattern("Rent");
        pattern.LastChargeDate = new DateTime(2026, 8, 1);
        pattern.Charges = [new(new DateTime(2026, 7, 1), 49m, "USD"), new(new DateTime(2026, 8, 1), 49m, "USD")];
        _handler.Subscriptions = [pattern];
        RecurringTransactionsSnapshot? stored = null;
        _snapshots.Setup(x => x.SetAsync(_snapshotKey, It.IsAny<RecurringTransactionsSnapshot>()))
            .Callback((string _, RecurringTransactionsSnapshot snapshot) => stored = snapshot)
            .Returns(Task.CompletedTask);
        _snapshots.Setup(x => x.GetAsync<RecurringTransactionsSnapshot>(_snapshotKey)).ReturnsAsync(() => stored);
        await using (var firstVisit = CreateContext())
        {
            firstVisit.Render<RecurringTransactionDetectorCard>().WaitForAssertion(() => Assert.NotNull(stored));
        }

        _time.SetUtcNow(new DateTime(2026, 8, 1, 12, 0, 0));
        _handler.Fails = true;
        await using var context = CreateContext();
        var cut = context.Render<RecurringTransactionDetectorCard>();

        cut.WaitForAssertion(() => Assert.Equal("still to pay in August, out of 49.00 USD", cut.Find(".fm-subtotal-caption").TextContent.Trim()));
    }

    [Fact]
    public async Task ADisposedCard_DoesNotWriteItsLateAnswerToTheSnapshot()
    {
        _handler.Subscriptions = [Pattern("Netflix")];
        _handler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var context = CreateContext();
        var cut = context.Render<RecurringTransactionDetectorCard>();
        cut.WaitForAssertion(() => Assert.Equal(1, _handler.Requests));

        // Called off a busy dispatcher, bUnit forgets the components before it detaches them, so nothing is disposed.
        await context.Renderer.Dispatcher.InvokeAsync(context.DisposeComponentsAsync);
        _handler.Gate.SetResult();
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        _snapshots.Verify(x => x.SetAsync(It.IsAny<string>(), It.IsAny<RecurringTransactionsSnapshot>()), Times.Never);
    }

    [Fact]
    public async Task ADisposedCard_CancelsItsRequest()
    {
        _handler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var context = CreateContext();
        var cut = context.Render<RecurringTransactionDetectorCard>();
        cut.WaitForAssertion(() => Assert.Equal(1, _handler.Requests));

        await context.Renderer.Dispatcher.InvokeAsync(context.DisposeComponentsAsync);

        Assert.True(_handler.LastToken.IsCancellationRequested);
        _handler.Gate.SetResult();
    }

    [Fact]
    public async Task AStoredSnapshot_IsPaintedBeforeTheRefreshReplacesIt()
    {
        _snapshots.Setup(x => x.GetAsync<RecurringTransactionsSnapshot>(_snapshotKey))
            .ReturnsAsync(new RecurringTransactionsSnapshot { UserId = 1, Currency = "USD", Data = [Pattern("Stored")] });
        _handler.Subscriptions = [Pattern("Fresh")];
        _handler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var context = CreateContext();

        var cut = context.Render<RecurringTransactionDetectorCard>();

        cut.WaitForAssertion(() => Assert.Equal(["Stored"], Names(cut)));
        _handler.Gate.SetResult();
        cut.WaitForAssertion(() => Assert.Equal(["Fresh"], Names(cut)));
    }

    [Fact]
    public async Task ASnapshotSavedBeforeAmountsWereConverted_IsNotPainted()
    {
        _snapshots.Setup(x => x.GetAsync<RecurringTransactionsSnapshot>("recurring-transactions:v3:1:USD"))
            .ReturnsAsync(new RecurringTransactionsSnapshot { UserId = 1, Currency = "USD", Data = [Pattern("Stored")] });
        _handler.Fails = true;
        await using var context = CreateContext();

        var cut = context.Render<RecurringTransactionDetectorCard>();

        cut.WaitForAssertion(() => Assert.Contains("Unable to load subscriptions.", cut.Markup));
        Assert.DoesNotContain("Stored", cut.Markup);
        Assert.Equal($"/api/RecurringTransactionDetector/Get/1?currencyId={DefaultCurrency.USD.Id}&includeIncome=false", _handler.LastRequest);
    }

    [Fact]
    public async Task AFailedLoad_ShowsTheErrorUntilRetrySucceeds()
    {
        _handler.Fails = true;
        _handler.Subscriptions = [Pattern("Netflix")];
        await using var context = CreateContext();
        var cut = context.Render<RecurringTransactionDetectorCard>();
        cut.WaitForAssertion(() => Assert.Contains("Unable to load subscriptions.", cut.Markup));

        _handler.Fails = false;
        // Find and click in one dispatcher turn, so a render in between cannot replace the button.
        await cut.InvokeAsync(() => cut.FindAll("button").Single(x => x.TextContent.Trim() == "Retry").ClickAsync(new()));

        cut.WaitForAssertion(() => Assert.Equal(["Netflix"], Names(cut)));
        Assert.DoesNotContain("Unable to load subscriptions.", cut.Markup);
    }

    private static List<string> Names(IRenderedComponent<RecurringTransactionDetectorCard> cut) =>
        cut.FindAll(".fm-subpay-name").Select(x => x.TextContent.Trim()).ToList();

    private static RecurringTransactionResult Pattern(string name) => new(name, 49m)
    {
        PatternId = Guid.NewGuid(),
        LastChargeDate = new DateTime(2026, 6, 28),
        LastAmount = 49m,
        Currency = "USD",
        PreviousAmount = 49m
    };

    private BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        context.AddStatusMessages();
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(() => new UserSession { UserId = 1, UserName = "tester", Password = "", UserRole = UserRole.User });
        context.Services.AddSingleton(login.Object);
        var settings = new Mock<ISettingsService>();
        settings.Setup(x => x.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.USD);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton<IDateTimeProvider>(_time);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator>(new SnapshotRefreshCoordinator(_snapshots.Object, NullLogger<SnapshotRefreshCoordinator>.Instance));
        context.Services.AddSingleton<DashboardCardsSnapshotStore>();
        context.Services.AddSingleton(new RecurringTransactionDetectorHttpClient(
            new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") }));
        return context;
    }

    private sealed class SubscriptionsHandler : HttpMessageHandler
    {
        public List<RecurringTransactionResult> Subscriptions { get; set; } = [];
        public bool Fails { get; set; }
        public int Requests { get; private set; }
        public string? LastRequest { get; private set; }
        public TaskCompletionSource? Gate { get; set; }
        public CancellationToken LastToken { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastToken = cancellationToken;
            LastRequest = request.RequestUri!.PathAndQuery;
            if (Gate is not null) await Gate.Task;
            return Fails
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Subscriptions) };
        }
    }
}