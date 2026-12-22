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
    private const string _snapshotKey = "recurring-transactions:v3:1:USD";

    private readonly Mock<ISnapshotService> _snapshots = new();
    private readonly SubscriptionsHandler _handler = new();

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
    public async Task TheStoredSnapshot_KeepsOnlyThisMonthsCharges()
    {
        var pattern = Pattern("Veg box");
        pattern.Charges = [new(new DateTime(2026, 6, 30), 40m), new(new DateTime(2026, 7, 1), 41m), new(new DateTime(2026, 7, 8), 42m)];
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
    public async Task AFailedLoad_ShowsTheErrorUntilRetrySucceeds()
    {
        _handler.Fails = true;
        _handler.Subscriptions = [Pattern("Netflix")];
        await using var context = CreateContext();
        var cut = context.Render<RecurringTransactionDetectorCard>();
        cut.WaitForAssertion(() => Assert.Contains("Unable to load subscriptions.", cut.Markup));

        _handler.Fails = false;
        await cut.FindAll("button").Single(x => x.TextContent.Trim() == "Retry").ClickAsync(new());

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
        PreviousAmount = 49m
    };

    private BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddMudServices();
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(() => new UserSession { UserId = 1, UserName = "tester", Password = "", UserRole = UserRole.User });
        context.Services.AddSingleton(login.Object);
        var settings = new Mock<ISettingsService>();
        settings.Setup(x => x.GetCurrencyAsync()).ReturnsAsync(DefaultCurrency.USD);
        context.Services.AddSingleton(settings.Object);
        context.Services.AddSingleton<IDateTimeProvider>(new FakeDateTimeProvider(new DateTime(2026, 7, 15, 12, 0, 0)));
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
        public TaskCompletionSource? Gate { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Gate is not null) await Gate.Task;
            return Fails
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Subscriptions) };
        }
    }
}