using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Shared.Services;

[Trait("Category", "Unit")]
public sealed class TransactionsSnapshotStoreTests
{
    private const string _scope = "range=3M;kinds=;currencies=;search=";
    private static readonly DateTime _oct15 = new(2026, 10, 15, 9, 30, 0, DateTimeKind.Utc);

    private readonly JsonSnapshotService _snapshots = new();
    private readonly TransactionsSnapshotStore _store;

    public TransactionsSnapshotStoreTests() => _store = NewSession();

    [Fact]
    public async Task FirstPage_IsStoredUnderOneKeyPerUser_AndPaintedWhole_OnTheNextRun()
    {
        var page = Model(new CurrencyTransactionLogItemDto(5, _oct15, -12.5m, "Rent", 1, "PLN", "Landlord", []),
            new BondTransactionLogItemDto(4, _oct15, 100m, "Bond buy", 3, "PLN", "EDO", []),
            new InvestmentTransactionLogItemDto(new InvestmentTransactionDto(3, 7, 1, InvestmentTransactionTypeDto.Buy, 2m, 10m, "PLN",
                DateOnly.FromDateTime(_oct15), null, "ETF", "TCK")));

        await Run(7, _scope, page);
        TransactionsFirstPageModel? painted = null;
        var result = await Run(7, _scope, page, onPainted: model => painted = model);

        Assert.Equal(["transactions-first-page:v1:7"], _snapshots.Keys);
        Assert.Equal(SnapshotRefreshOutcome.Unchanged, result.Outcome);
        Assert.Equal(1, _snapshots.WriteCount);
        // Every kind survives the JSON round trip with all its fields, and so does the cursor the next page continues from.
        Assert.True(JsonContentComparer<TransactionsFirstPageModel>.Default.Equals(page, painted));
    }

    [Fact]
    public async Task SnapshotWithDividendAndRunningTotals_RestoresIdentically()
    {
        var dividend = new DividendTransactionLogItemDto(2, 1, "ETF", "TCK", DateOnly.FromDateTime(_oct15), 12.345m, "USD", "Payout");
        var page = new TransactionsFirstPageModel(new TransactionLogItemsPageDto([
            new CurrencyTransactionLogItemDto(5, _oct15, -12.5m, "Rent", 1, "PLN", "Landlord", [], BalanceAfter: 150.25m),
            new BondTransactionLogItemDto(4, _oct15, 2.5m, "Bond buy", 3, "PLN", "EDO", [], PositionAfter: 12.5m),
            dividend
        ], new(_oct15.Date, TransactionKindDto.Dividend, dividend.Id)), OwnerHasNoTransactions: false);
        var scope = TransactionsSnapshotStore.BuildScope("3M", null, null,
            [TransactionKind.Cash, TransactionKind.Bond, TransactionKind.Dividend], [], null);
        await Run(7, scope, page);
        TransactionsFirstPageModel? painted = null;

        var result = await Run(7, scope, page, onPainted: model => painted = model, store: NewSession());

        Assert.Equal(SnapshotRefreshOutcome.Unchanged, result.Outcome);
        Assert.NotNull(painted);
        Assert.Equal(150.25m, Assert.IsType<CurrencyTransactionLogItemDto>(painted.Page.Items[0]).BalanceAfter);
        Assert.Equal(12.5m, Assert.IsType<BondTransactionLogItemDto>(painted.Page.Items[1]).PositionAfter);
        Assert.Equal(dividend, Assert.IsType<DividendTransactionLogItemDto>(painted.Page.Items[2]));
        Assert.Equal(page.Page.NextCursor, painted.Page.NextCursor);
        Assert.True(JsonContentComparer<TransactionsFirstPageModel>.Default.Equals(page, painted));
    }

    [Fact]
    public async Task SnapshotOfAnotherScope_IsNotPainted()
    {
        await Run(7, _scope, Model());

        var painted = false;
        var result = await Run(7, "range=1M;kinds=;currencies=;search=", Model(), onPainted: _ => painted = true);

        Assert.False(painted);
        Assert.Equal(SnapshotRefreshOutcome.Refreshed, result.Outcome);
    }

    [Fact]
    public async Task SnapshotOfAnotherUser_IsNotPainted()
    {
        await Run(7, _scope, Model());

        var painted = false;
        await Run(8, _scope, Model(), onPainted: _ => painted = true);

        Assert.False(painted);
        Assert.Equal(["transactions-first-page:v1:7", "transactions-first-page:v1:8"], _snapshots.Keys.Order());
    }

    [Fact]
    public async Task SnapshotSavedBeforeTheUsersOwnChange_IsNotPainted_AndTheFreshPageReplacesIt()
    {
        await Run(7, _scope, Model());
        await new TransactionDataSynchronizationService([_store]).NotifyTransactionsChangedAsync();

        var painted = false;
        var missing = false;
        var afterChange = await Run(7, _scope, Model(), onPainted: _ => painted = true, onMissing: () => missing = true);
        var nextVisit = await Run(7, _scope, Model());

        Assert.False(painted);
        Assert.True(missing);
        Assert.Equal(SnapshotRefreshOutcome.Refreshed, afterChange.Outcome);
        Assert.True(nextVisit.SnapshotPainted, "the page saved after the change is painted again");
    }

    [Fact]
    public async Task PublishedChange_DeletesTheStoredPage_SoALaterSessionDoesNotPaintIt()
    {
        await Run(7, _scope, Model());

        await new TransactionDataSynchronizationService([_store]).NotifyTransactionsChangedAsync();

        // A reload of the app, or another tab: a new store with no memory of the change.
        Assert.Equal(["transactions-changed-at:v1:7"], _snapshots.Keys);
        var painted = false;
        await Run(7, _scope, Model(), onPainted: _ => painted = true, store: NewSession());
        Assert.False(painted);
    }

    [Fact]
    public async Task PageFetchedWhileAChangeWasPublished_IsNotPaintedLater()
    {
        var synchronization = new TransactionDataSynchronizationService([_store]);
        await _store.RefreshFirstPageAsync(7, _scope, new RefreshVersionGate(), claimedVersion: null, fetchAsync: async () =>
        {
            // The change lands while the request is out, so the response may predate it.
            await synchronization.NotifyTransactionsChangedAsync();
            return Model();
        });
        Assert.Contains("transactions-first-page:v1:7", _snapshots.Keys);

        var painted = false;
        await Run(7, _scope, Model(), onPainted: _ => painted = true);

        Assert.False(painted);
    }

    [Fact]
    public async Task PageSavedInAnotherTabAfterAChangeHere_IsNotPaintedByAnyLaterSession_UntilAFreshOneIsSaved()
    {
        var otherTab = NewSession();
        // The other tab's request is out when this tab publishes a change, and saves its page afterwards.
        await otherTab.RefreshFirstPageAsync(7, _scope, new RefreshVersionGate(), claimedVersion: null, fetchAsync: async () =>
        {
            await new TransactionDataSynchronizationService([_store]).NotifyTransactionsChangedAsync();
            return Model();
        });
        Assert.Contains("transactions-first-page:v1:7", _snapshots.Keys);

        var paintedAfterReload = false;
        await Run(7, _scope, Model(), onPainted: _ => paintedAfterReload = true, store: NewSession());
        var nextVisit = await Run(7, _scope, Model(), store: NewSession());

        Assert.False(paintedAfterReload);
        Assert.True(nextVisit.SnapshotPainted, "a page whose request started after the change is painted again");
    }

    [Fact]
    public async Task FailingToDeleteTheStoredPage_DoesNotFailThePublisher_AndThisSessionStillRefusesIt()
    {
        var snapshots = new Mock<ISnapshotService>();
        snapshots.Setup(service => service.RemoveAsync(It.IsAny<string>())).ThrowsAsync(new InvalidOperationException("storage"));
        var store = new TransactionsSnapshotStore(new SnapshotRefreshCoordinator(_snapshots, NullLogger<SnapshotRefreshCoordinator>.Instance),
            snapshots.Object, LoggedIn(7), NullLogger<TransactionsSnapshotStore>.Instance);
        await Run(7, _scope, Model(), store: store);

        await new TransactionDataSynchronizationService([store]).NotifyTransactionsChangedAsync();

        var painted = false;
        await Run(7, _scope, Model(), onPainted: _ => painted = true, store: store);
        Assert.False(painted);
    }

    [Fact]
    public void Scope_KeepsAPresetByName_AndACustomRangeByItsDays()
    {
        Assert.Equal(_scope, TransactionsSnapshotStore.BuildScope("3M", new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), [], [], null));
        Assert.Equal("range=Custom:2026-01-01..2026-01-31;kinds=;currencies=;search=",
            TransactionsSnapshotStore.BuildScope("Custom", new DateTime(2026, 1, 1), new DateTime(2026, 1, 31, 23, 59, 59), [], [], null));
        Assert.NotEqual(
            TransactionsSnapshotStore.BuildScope("Custom", new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), [], [], null),
            TransactionsSnapshotStore.BuildScope("Custom", new DateTime(2026, 1, 2), new DateTime(2026, 1, 31), [], [], null));
    }

    [Fact]
    public void Scope_IgnoresFilterOrderAndCase_ButNotTheirValues()
    {
        var scope = TransactionsSnapshotStore.BuildScope("1M", null, null, [TransactionKind.Bond, TransactionKind.Cash], ["usd", "PLN"], " rent ");

        Assert.Equal("range=1M;kinds=Cash,Bond;currencies=PLN,USD;search=rent", scope);
        Assert.Equal(scope, TransactionsSnapshotStore.BuildScope("1M", null, null, [TransactionKind.Cash, TransactionKind.Bond], ["PLN", "USD"], "rent"));
        Assert.Equal("range=1M;kinds=Cash,Bond,Dividend;currencies=PLN,USD;search=rent",
            TransactionsSnapshotStore.BuildScope("1M", null, null, [TransactionKind.Dividend, TransactionKind.Bond, TransactionKind.Cash], ["PLN", "USD"], "rent"));
        Assert.NotEqual(scope, TransactionsSnapshotStore.BuildScope("1M", null, null, [TransactionKind.Cash], ["PLN", "USD"], "rent"));
        Assert.NotEqual(scope, TransactionsSnapshotStore.BuildScope("1M", null, null, [TransactionKind.Cash, TransactionKind.Bond], ["PLN"], "rent"));
        Assert.NotEqual(scope, TransactionsSnapshotStore.BuildScope("1M", null, null, [TransactionKind.Cash, TransactionKind.Bond], ["PLN", "USD"], "rental"));
    }

    [Fact]
    public async Task Scope_IncludesLabels_IgnoringCaseOrderAndWhitespace_AndKeepingEmptyUnchanged()
    {
        // No labels, empty, or whitespace-only keeps the existing scope string unchanged.
        Assert.Equal(_scope, TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, labels: []));
        Assert.Equal(_scope, TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, labels: [" ", ""]));

        var scope = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, labels: [" rent ", "Groceries", "GROCERIES"]);
        var sameScope = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, labels: ["groceries", "Rent"]);
        var otherScope = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, labels: ["Groceries"]);

        Assert.Equal("range=3M;kinds=;currencies=;labels=GROCERIES,RENT;search=", scope);
        Assert.Equal(scope, sameScope);
        Assert.NotEqual(_scope, scope);
        Assert.NotEqual(scope, otherScope);
        // Delimiters inside a label name cannot collide with separate labels or with the search text.
        Assert.NotEqual(
            TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, labels: ["a,b"]),
            TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, labels: ["a", "b"]));
        Assert.NotEqual(
            TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, labels: ["a;search=b"]),
            TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], "b", labels: ["a"]));

        // A snapshot saved under one label set paints under the same set (any case/order), but never under another or none.
        await Run(7, scope, Model());
        var paintedUnderSame = false;
        await Run(7, sameScope, Model(), onPainted: _ => paintedUnderSame = true);
        Assert.True(paintedUnderSame);

        var paintedUnderOther = false;
        await Run(7, otherScope, Model(), onPainted: _ => paintedUnderOther = true);
        Assert.False(paintedUnderOther);

        await Run(7, scope, Model());
        var paintedUnderNone = false;
        await Run(7, _scope, Model(), onPainted: _ => paintedUnderNone = true);
        Assert.False(paintedUnderNone);
    }

    [Fact]
    public async Task Scope_DiffersByDirection_AndKeepsAllUnchanged()
    {
        var allScope = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, direction: null);
        var inScope = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, direction: TransactionFlow.In);
        var outScope = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, direction: TransactionFlow.Out);

        Assert.Equal(_scope, allScope);
        Assert.Equal("range=3M;kinds=;currencies=;direction=In;search=", inScope);
        Assert.Equal("range=3M;kinds=;currencies=;direction=Out;search=", outScope);
        Assert.Equal(allScope, TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], null, direction: (TransactionFlow)99));
        Assert.NotEqual(inScope, allScope);
        Assert.NotEqual(outScope, allScope);
        Assert.NotEqual(inScope, outScope);

        await Run(7, inScope, Model());
        var paintedUnderOut = false;
        var paintedUnderAll = false;
        await Run(7, outScope, Model(), onPainted: _ => paintedUnderOut = true);
        await Run(7, allScope, Model(), onPainted: _ => paintedUnderAll = true);

        Assert.False(paintedUnderOut);
        Assert.False(paintedUnderAll);
    }

    [Fact]
    public async Task Scope_CombinesDirectionAndLabels_InDeterministicOrder()
    {
        var inWithLabels = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], "shop",
            direction: TransactionFlow.In, labels: [" rent ", "Groceries"]);
        var outWithLabels = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], "shop",
            direction: TransactionFlow.Out, labels: ["groceries", "Rent"]);
        var inWithoutLabels = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], "shop",
            direction: TransactionFlow.In);
        var allWithLabels = TransactionsSnapshotStore.BuildScope("3M", null, null, [], [], "shop",
            labels: ["Groceries", "Rent"]);

        Assert.Equal("range=3M;kinds=;currencies=;direction=In;labels=GROCERIES,RENT;search=shop", inWithLabels);
        Assert.Equal("range=3M;kinds=;currencies=;direction=Out;labels=GROCERIES,RENT;search=shop", outWithLabels);
        Assert.NotEqual(inWithLabels, outWithLabels);
        Assert.NotEqual(inWithLabels, inWithoutLabels);
        Assert.NotEqual(inWithLabels, allWithLabels);

        await Run(7, inWithLabels, Model());
        var paintedUnderOut = false;
        var paintedUnderNoLabels = false;
        await Run(7, outWithLabels, Model(), onPainted: _ => paintedUnderOut = true);
        await Run(7, inWithoutLabels, Model(), onPainted: _ => paintedUnderNoLabels = true);
        Assert.False(paintedUnderOut);
        Assert.False(paintedUnderNoLabels);
    }

    private TransactionsSnapshotStore NewSession() =>
        new(new SnapshotRefreshCoordinator(_snapshots, NullLogger<SnapshotRefreshCoordinator>.Instance), _snapshots, LoggedIn(7),
            NullLogger<TransactionsSnapshotStore>.Instance);

    private static ILoginService LoggedIn(int userId)
    {
        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).ReturnsAsync(new UserSession
        {
            UserId = userId,
            UserName = "guest",
            Password = string.Empty,
            UserRole = UserRole.User
        });
        return login.Object;
    }

    private Task<SnapshotRefreshResult<TransactionsFirstPageModel>> Run(int userId, string scope, TransactionsFirstPageModel fresh,
        Action<TransactionsFirstPageModel>? onPainted = null, Action? onMissing = null, TransactionsSnapshotStore? store = null)
    {
        return (store ?? _store).RefreshFirstPageAsync(userId, scope, new RefreshVersionGate(), claimedVersion: null,
            fetchAsync: () => Task.FromResult<TransactionsFirstPageModel?>(fresh),
            onSnapshotPainted: model =>
            {
                onPainted?.Invoke(model);
                return Task.CompletedTask;
            },
            onSnapshotMissing: () =>
            {
                onMissing?.Invoke();
                return Task.CompletedTask;
            });
    }

    private static TransactionsFirstPageModel Model(params TransactionLogItemDto[] items) =>
        new(new TransactionLogItemsPageDto(items, new TransactionLogCursorDto(_oct15, TransactionKindDto.Cash, 5)), OwnerHasNoTransactions: false);
}