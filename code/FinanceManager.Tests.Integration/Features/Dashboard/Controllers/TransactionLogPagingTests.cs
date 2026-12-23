using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Contracts.Transactions.Cash;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Dashboard.Controllers;

[Trait("Category", "Integration")]
public class TransactionLogPagingTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private readonly Mock<IUserPlanVerifier> _planVerifier = new();
    private TestDatabase? _database;

    // The plan mock is per instance, so the host is too.
    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _planVerifier.Setup(x => x.CanAddMoreEntries(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(true);
        services.AddSingleton(_planVerifier.Object);
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor is not null)
            services.Remove(descriptor);
        _database = new TestDatabase();
        services.AddSingleton(_database.Context);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(100)]
    public async Task Page_WalksOwnerHistoryThroughTypedClient_WithoutGapsOrDuplicates(int pageSize)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        var client = new TransactionLogHttpClient(Client);
        List<TransactionHistoryItem> walked = [];
        TransactionLogCursor? cursor = null;
        for (var i = 0; ; i++)
        {
            Assert.True(i < 10, "Cursor did not advance.");
            var page = await client.GetItemsPage(641, TransactionLogQuery.Latest(pageSize) with { Cursor = cursor }, ct);
            walked.AddRange(page.Items);
            if ((cursor = page.NextCursor) is null)
                break;
        }

        // The whole history, down to the entry two days earlier.
        Assert.Equal([.. _seededDay, (TransactionKind.Cash, 4L)], walked.Select(item => (item.Kind, item.EntryId)));
        Assert.All(walked.OfType<InvestmentTransactionHistoryItem>(), item => Assert.Equal(("GBX", 1m, 2m), (item.Transaction.Currency, item.Transaction.Quantity, item.Transaction.UnitPrice)));
        var intraday = await client.GetItemsPage(641, new(day.AddHours(1), day.AddDays(1)), ct);
        Assert.Equal(3, Assert.Single(intraday.Items).EntryId);
        var empty = await client.GetItemsPage(641, new(day.AddYears(1), day.AddYears(2)), ct);
        Assert.Empty(empty.Items);
        Assert.Null(empty.NextCursor);
    }

    // Owner 641's entries of the seeded day in feed order: newest first, then by entry ID, then cash, bond, investment.
    private static readonly (TransactionKind Kind, long EntryId)[] _seededDay =
    [
        (TransactionKind.Cash, 3), (TransactionKind.Cash, 2), (TransactionKind.Bond, 2), (TransactionKind.Investment, 2),
        (TransactionKind.Cash, 1), (TransactionKind.Bond, 1), (TransactionKind.Investment, 1)
    ];

    // Owner 641 has cash in two currencies, bond units and trades. User 999 has entries of every kind
    // on the same day, which must never show up.
    private async Task<DateTime> SeedHistoryAsync(CancellationToken ct)
    {
        var day = new DateTime(2024, 3, 5, 0, 0, 0, DateTimeKind.Utc);
        var db = _database!.Context;
        db.Currencies.Add(DefaultCurrency.USD);
        db.CurrencyEntries.AddRange(
            new CashEntry(1, day, 1) { UserId = 641, CurrencyId = 0 }, new CashEntry(2, day, 2) { UserId = 641, CurrencyId = 1 },
            new CashEntry(3, day.AddHours(1), 3) { UserId = 641, CurrencyId = 0 },
            new CashEntry(4, day.AddDays(-2), 4) { UserId = 641, CurrencyId = 0 },
            new CashEntry(99, day, 99) { UserId = 999, CurrencyId = 0 });
        db.Set<BondDetails>().Add(new BondDetails("Bond name", "Issuer", DateOnly.FromDateTime(day), DateOnly.FromDateTime(day.AddYears(1)), []) { Id = 7 });
        db.BondEntries.AddRange(new BondEntry(1, day, 1, 7) { UserId = 641 }, new BondEntry(2, day, 2, 7) { UserId = 641 }, new BondEntry(98, day, 98, 7) { UserId = 999 });
        db.AssetListings.Add(new AssetListing
        {
            Id = 1,
            Asset = new Asset { Id = 1, Name = "Asset" },
            Ticker = "HIST",
            ExchangeMic = "XWAR",
            ExchangeName = "Warsaw",
            TradingCurrency = "PLN"
        });
        db.InvestmentTransactions.AddRange(
            new InvestmentTransaction { EntryId = 1, UserId = 641, AssetListingId = 1, TradeDate = DateOnly.FromDateTime(day), Type = InvestmentTransactionType.Buy, Quantity = 1, UnitPrice = 2, Currency = "GBX" },
            new InvestmentTransaction { EntryId = 97, UserId = 999, AssetListingId = 1, TradeDate = DateOnly.FromDateTime(day), Type = InvestmentTransactionType.Buy, Quantity = 1, UnitPrice = 2, Currency = "PLN" },
            new InvestmentTransaction { EntryId = 2, UserId = 641, AssetListingId = 1, TradeDate = DateOnly.FromDateTime(day), Type = InvestmentTransactionType.Buy, Quantity = 1, UnitPrice = 2, Currency = "GBX" });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        Authorize("owner", 641, UserRole.User);
        return day;
    }

    [Theory]
    [InlineData(TransactionKind.Cash, " pln ", 2)]
    [InlineData(TransactionKind.Bond, "PLN", 2)]
    [InlineData(TransactionKind.Investment, "gbx", 2)]
    [InlineData(TransactionKind.Investment, "PLN", 0)]
    [InlineData(TransactionKind.Cash, "XYZ", 0)]
    public async Task KindAndCurrencyFiltersApplyTogether(TransactionKind kind, string code, int expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        var page = await new TransactionLogHttpClient(Client).GetItemsPage(641, new(day, day.AddDays(1), Kinds: [kind], Currencies: [code]), ct);
        Assert.Equal(expected, page.Items.Count);
        Assert.All(page.Items, row => Assert.Equal(kind, row.Kind));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FilteredPage_WalksEveryPageOfTheSelectionWithoutGapsOrDuplicates(int pageSize)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        var client = new TransactionLogHttpClient(Client);
        var query = new TransactionLogQuery(day, day.AddDays(1), pageSize, Kinds: [TransactionKind.Cash, TransactionKind.Bond], Currencies: [" pln "]);

        List<(TransactionKind Kind, long EntryId)> walked = [];
        TransactionLogCursor? cursor = null;
        for (var i = 0; ; i++)
        {
            Assert.True(i < 10, "Cursor did not advance.");
            var page = await client.GetItemsPage(641, query with { Cursor = cursor }, ct);
            Assert.True(page.Items.Count <= pageSize);
            walked.AddRange(page.Items.Select(item => (item.Kind, item.EntryId)));
            if ((cursor = page.NextCursor) is null)
                break;
        }

        // Owner 641's PLN cash entries 3 and 1 and bond entries 1 and 2, newest first with ties broken by id, then kind;
        // USD cash entry 2 and every GBX trade are filtered out.
        Assert.Equal([(TransactionKind.Cash, 3L), (TransactionKind.Bond, 2L), (TransactionKind.Cash, 1L), (TransactionKind.Bond, 1L)], walked);
    }

    // Cash counts by the sign of its amount, bonds by the sign of the units change and trades by side (a sale is In, a
    // purchase Out). Dividends count as In. Zero amounts match neither direction. User 999's entries never show up.
    [Theory]
    [InlineData(TransactionFlow.Out, 1)]
    [InlineData(TransactionFlow.Out, 2)]
    [InlineData(TransactionFlow.In, 1)]
    [InlineData(TransactionFlow.In, 4)]
    public async Task DirectionFilter_WalksEveryPageOfThatDirection_ForTheOwnerOnly(TransactionFlow direction, int pageSize)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedDirectionsAsync(ct);
        await SeedDividendsAsync(day, ct);
        var client = new TransactionLogHttpClient(Client);
        var query = new TransactionLogQuery(day, day.AddDays(1), pageSize, Direction: direction);

        List<(TransactionKind Kind, long EntryId)> walked = [];
        TransactionLogCursor? cursor = null;
        for (var i = 0; ; i++)
        {
            Assert.True(i < 20, "Cursor did not advance.");
            var page = await client.GetItemsPage(641, query with { Cursor = cursor }, ct);
            Assert.True(page.Items.Count <= pageSize);
            walked.AddRange(page.Items.Select(item => (item.Kind, item.EntryId)));
            if ((cursor = page.NextCursor) is null)
                break;
        }

        List<(TransactionKind, long)> expected = direction == TransactionFlow.Out
            ? [(TransactionKind.Cash, 5L), (TransactionKind.Bond, 3L), (TransactionKind.Investment, 2L), (TransactionKind.Investment, 1L)]
            : [(TransactionKind.Cash, 3L), (TransactionKind.Investment, 3L), (TransactionKind.Cash, 2L), (TransactionKind.Bond, 2L),
                (TransactionKind.Dividend, 2L), (TransactionKind.Cash, 1L), (TransactionKind.Bond, 1L), (TransactionKind.Dividend, 1L)];
        Assert.Equal(expected, walked);
    }

    [Fact]
    public async Task DirectionFilter_CombinesWithKindCurrencyAndSearch()
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedDirectionsAsync(ct);
        await SeedDividendsAsync(day, ct);
        var client = new TransactionLogHttpClient(Client);

        var cashOut = await client.GetItemsPage(641, new(day, day.AddDays(1), 100, Kinds: [TransactionKind.Cash], Currencies: ["PLN"],
            Direction: TransactionFlow.Out), ct);
        var searchedIn = await client.GetItemsPage(641, new(day, day.AddDays(1), 100, Search: "HIST", Direction: TransactionFlow.In), ct);
        var dividendsIn = await client.GetItemsPage(641, new(day, day.AddDays(1), 100, Kinds: [TransactionKind.Dividend],
            Direction: TransactionFlow.In), ct);
        var dividendsOut = await client.GetItemsPage(641, new(day, day.AddDays(1), 100, Kinds: [TransactionKind.Dividend],
            Direction: TransactionFlow.Out), ct);

        Assert.Equal([5L], cashOut.Items.Select(item => item.EntryId));
        Assert.Equal([(TransactionKind.Investment, 3L), (TransactionKind.Dividend, 2L), (TransactionKind.Dividend, 1L)],
            searchedIn.Items.Select(item => (item.Kind, item.EntryId)));
        Assert.Equal([2L, 1L], dividendsIn.Items.Select(item => item.EntryId));
        Assert.Empty(dividendsOut.Items);
    }

    [Theory]
    [InlineData("api/TransactionLog/ItemsPage/999?start=2024-03-05&end=2024-03-06&direction=Out", HttpStatusCode.Forbidden)]
    [InlineData("api/TransactionLog/ItemsPage/641?start=2024-03-05&end=2024-03-06&direction=sideways", HttpStatusCode.BadRequest)]
    [InlineData("api/TransactionLog/ItemsPage/641?start=2024-03-05&end=2024-03-06&direction=7", HttpStatusCode.BadRequest)]
    [InlineData("api/TransactionLog/ItemsPage/641?start=2024-03-05&end=2024-03-06&direction=out", HttpStatusCode.OK)]
    public async Task DirectionQuery_IsOwnerOnly_AndRejectsUnknownValues(string url, HttpStatusCode expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedDirectionsAsync(ct);

        Assert.Equal(expected, (await Client.GetAsync(url, ct)).StatusCode);
    }

    // On top of SeedHistoryAsync (all owner amounts positive, both owner trades purchases): an outgoing and a zero
    // cash entry, an outgoing bond entry and a sale for owner 641, and one of each direction for user 999.
    private async Task<DateTime> SeedDirectionsAsync(CancellationToken ct)
    {
        var day = await SeedHistoryAsync(ct);
        var db = _database!.Context;
        db.CurrencyEntries.AddRange(
            new CashEntry(5, day, -6) { UserId = 641, CurrencyId = 0 }, new CashEntry(6, day, 0) { UserId = 641, CurrencyId = 0 },
            new CashEntry(96, day, -9) { UserId = 999, CurrencyId = 0 });
        db.BondEntries.AddRange(new BondEntry(3, day, -1, 7) { UserId = 641 }, new BondEntry(95, day, -4, 7) { UserId = 999 });
        db.InvestmentTransactions.AddRange(
            new InvestmentTransaction { EntryId = 3, UserId = 641, AssetListingId = 1, TradeDate = DateOnly.FromDateTime(day), Type = InvestmentTransactionType.Sell, Quantity = 1, UnitPrice = 2, Currency = "GBX" },
            new InvestmentTransaction { EntryId = 94, UserId = 999, AssetListingId = 1, TradeDate = DateOnly.FromDateTime(day), Type = InvestmentTransactionType.Sell, Quantity = 1, UnitPrice = 2, Currency = "GBX" });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return day;
    }

    // What the Transactions page writes: entries created through the owner routes belong in
    // the log and answer the same kind and currency filters.
    [Fact]
    public async Task EntriesCreatedThroughTheOwnerRoutes_Appear_AndFilterByKindAndCurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        var cash = await new CashTransactionsHttpClient(Client).CreateAsync(new CreateCashEntryRequest(1, day.AddHours(5), -4m, "Owner cash", null), ct);
        var bond = await new BondTransactionsHttpClient(Client).CreateAsync(new SaveBondEntryRequest(7, day.AddHours(6), 3m, "Owner bond"), ct);
        var trade = await new InvestmentTradesHttpClient(Client).CreateAsync(
            new CreateInvestmentTradeRequest(1, InvestmentTransactionTypeDto.Buy, 2m, 10m, "PLN", DateOnly.FromDateTime(day)), ct);
        var client = new TransactionLogHttpClient(Client);
        TransactionLogQuery Query(TransactionKind[]? kinds = null, string[]? currencies = null) =>
            new(day, day.AddDays(1), 100, null, kinds, currencies, null);

        var all = (await client.GetItemsPage(641, Query(), ct)).Items;

        Assert.All([(TransactionKind.Cash, cash.EntryId), (TransactionKind.Bond, bond.EntryId), (TransactionKind.Investment, trade.Id)],
            key => Assert.Single(all, item => (item.Kind, item.EntryId) == key));
        var usdCash = (await client.GetItemsPage(641, Query([TransactionKind.Cash], ["USD"]), ct)).Items;
        Assert.Contains(usdCash, item => item.EntryId == cash.EntryId);
        Assert.All(usdCash, item => Assert.Equal(TransactionKind.Cash, item.Kind));
        var plnBonds = (await client.GetItemsPage(641, Query([TransactionKind.Bond], ["PLN"]), ct)).Items;
        Assert.Contains(plnBonds, item => item.EntryId == bond.EntryId);
        var plnTrades = (await client.GetItemsPage(641, Query([TransactionKind.Investment], ["PLN"]), ct)).Items;
        Assert.Equal([trade.Id], plnTrades.Select(item => item.EntryId));
        var plnCash = (await client.GetItemsPage(641, Query([TransactionKind.Cash], ["PLN"]), ct)).Items;
        Assert.DoesNotContain(plnCash, item => item.EntryId == cash.EntryId);
    }

    [Fact]
    public async Task Currencies_ListsTheOwnersCurrenciesWithoutQuoteUnits()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedHistoryAsync(ct);

        // Owner 641 holds PLN and USD cash, PLN bonds and GBX trades; the GBX quote unit is never offered.
        Assert.Equal(["PLN", "USD"], await new TransactionLogHttpClient(Client).GetCurrencies(641, ct));
        Assert.Equal(HttpStatusCode.Forbidden, (await Client.GetAsync("api/TransactionLog/Currencies/999", ct)).StatusCode);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(100)]
    public async Task ItemsPage_WalksTheSameRowsAsPage_AsTypedEntriesWithTheirLabels(int pageSize)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        var db = _database!.Context;
        var label = new FinancialLabel { Name = "Long term" };
        db.FinancialLabels.Add(label);
        (await db.InvestmentTransactions.SingleAsync(t => t.EntryId == 1, ct)).Labels = [label];
        (await db.CurrencyEntries.SingleAsync(e => e.EntryId == 2, ct)).Labels = [label];
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var client = new TransactionLogHttpClient(Client);
        var query = new TransactionLogQuery(day, day.AddDays(1), pageSize);

        List<TransactionHistoryItem> actual = [];
        TransactionLogCursor? cursor = null;
        for (var i = 0; ; i++)
        {
            Assert.True(i < 10, "Cursor did not advance.");
            var page = await client.GetItemsPage(641, query with { Cursor = cursor }, ct);
            actual.AddRange(page.Items);
            if ((cursor = page.NextCursor) is null)
                break;
        }

        Assert.Equal(_seededDay, actual.Select(item => (item.Kind, item.EntryId)));
        var savings = Assert.IsType<CurrencyTransactionHistoryItem>(actual.Single(item => item.Kind == TransactionKind.Cash && item.EntryId == 2));
        Assert.Equal(("USD", 1, "Long term"),
            (savings.Currency, savings.Entry.CurrencyId, savings.Entry.Labels.Single().Name));
        Assert.All(actual.OfType<BondTransactionHistoryItem>(), bond => Assert.Equal(7, bond.Entry.BondDetailsId));
        var trade = actual.OfType<InvestmentTransactionHistoryItem>().Single(item => item.EntryId == 1).Transaction;
        Assert.Equal(("HIST", "Long term"), (trade.Ticker, Assert.Single(trade.Labels!).Name));

        // Saving the trade as the edit form does (labels from the row's DTO) keeps its label.
        await new InvestmentTradesHttpClient(Client).UpdateAsync(trade.Id, new UpdateInvestmentTradeRequest(trade.AssetListingId,
            trade.Type, 3m, trade.UnitPrice, trade.Currency, trade.TradeDate, trade.Fee, trade.Notes, [.. trade.Labels!.Select(l => l.Id)]), ct);
        var reloaded = await client.GetItemsPage(641, query with { PageSize = 100, Kinds = [TransactionKind.Investment] }, ct);
        var edited = reloaded.Items.OfType<InvestmentTransactionHistoryItem>().Single(item => item.EntryId == 1).Transaction;
        Assert.Equal((3m, "Long term"), (edited.Quantity, Assert.Single(edited.Labels!).Name));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(100)]
    public async Task LabelFilter_WalksEveryPageOfTheLabelledEntries_ForTheOwnerOnly(int pageSize)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedLabelsAsync(ct);
        await SeedDividendsAsync(day, ct);
        var client = new TransactionLogHttpClient(Client);
        var query = new TransactionLogQuery(day, day.AddDays(1), pageSize, Labels: ["GROCERIES"]);

        List<(TransactionKind Kind, long EntryId)> walked = [];
        TransactionLogCursor? cursor = null;
        for (var i = 0; ; i++)
        {
            Assert.True(i < 10, "Cursor did not advance.");
            var page = await client.GetItemsPage(641, query with { Cursor = cursor }, ct);
            Assert.True(page.Items.Count <= pageSize);
            walked.AddRange(page.Items.Select(item => (item.Kind, item.EntryId)));
            if ((cursor = page.NextCursor) is null)
                break;
        }

        // Owner 641's cash 3 and 1, bond 2 and trade 2 carry "Groceries" in some casing; user 999's labelled entries never show.
        Assert.Equal([(TransactionKind.Cash, 3L), (TransactionKind.Bond, 2L), (TransactionKind.Investment, 2L), (TransactionKind.Cash, 1L)], walked);
    }

    // Combining direction and label filters narrows each stream on the server before paging across cash, bonds and trades;
    // zero-amount entries match neither direction, dividends have no labels so even In + label excludes them, and user 999 never leaks.
    [Theory]
    [InlineData(TransactionFlow.In, 1)]
    [InlineData(TransactionFlow.In, 2)]
    [InlineData(TransactionFlow.In, 100)]
    [InlineData(TransactionFlow.Out, 1)]
    [InlineData(TransactionFlow.Out, 2)]
    [InlineData(TransactionFlow.Out, 100)]
    public async Task DirectionAndLabelFilters_WalkEveryMatchingKind_WithoutGapsOrDividends(TransactionFlow direction, int pageSize)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedDirectionsAsync(ct);
        await SeedDividendsAsync(day, ct);
        var db = _database!.Context;
        var groceries = new FinancialLabel { Name = "Groceries" };
        var rent = new FinancialLabel { Name = "Rent" };
        db.FinancialLabels.AddRange(groceries, rent);
        // Owner 641: In cash (3, 1), Out cash (5), zero cash (6), In sell trade (3), Out buy trade (2),
        // In bond (2), Out bond (3) all carry Groceries; In cash (2) carries Rent. User 999 carries Groceries on both directions.
        foreach (var id in new long[] { 1, 3, 5, 6, 96, 99 })
            (await db.CurrencyEntries.SingleAsync(e => e.EntryId == id, ct)).Labels = [groceries];
        (await db.CurrencyEntries.SingleAsync(e => e.EntryId == 2, ct)).Labels = [rent];
        foreach (var id in new long[] { 2, 3, 94, 97 })
            (await db.InvestmentTransactions.SingleAsync(t => t.EntryId == id, ct)).Labels = [groceries];
        (await db.BondEntries.SingleAsync(e => e.EntryId == 2, ct)).Labels = [new FinancialLabel { Name = "groceries" }];
        (await db.BondEntries.SingleAsync(e => e.EntryId == 3, ct)).Labels = [new FinancialLabel { Name = "Groceries" }];
        (await db.BondEntries.SingleAsync(e => e.EntryId == 95, ct)).Labels = [new FinancialLabel { Name = "Groceries" }];
        (await db.BondEntries.SingleAsync(e => e.EntryId == 98, ct)).Labels = [new FinancialLabel { Name = "Groceries" }];
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var client = new TransactionLogHttpClient(Client);
        var query = new TransactionLogQuery(day, day.AddDays(1), pageSize, Direction: direction, Labels: ["GROCERIES"]);

        List<(TransactionKind Kind, long EntryId)> walked = [];
        TransactionLogCursor? cursor = null;
        for (var i = 0; ; i++)
        {
            Assert.True(i < 20, "Cursor did not advance.");
            var page = await client.GetItemsPage(641, query with { Cursor = cursor }, ct);
            Assert.True(page.Items.Count <= pageSize);
            walked.AddRange(page.Items.Select(item => (item.Kind, item.EntryId)));
            if ((cursor = page.NextCursor) is null)
                break;
        }

        List<(TransactionKind, long)> expected = direction == TransactionFlow.In
            ? [(TransactionKind.Cash, 3L), (TransactionKind.Investment, 3L), (TransactionKind.Bond, 2L), (TransactionKind.Cash, 1L)]
            : [(TransactionKind.Cash, 5L), (TransactionKind.Bond, 3L), (TransactionKind.Investment, 2L)];
        Assert.Equal(expected, walked);
    }

    [Fact]
    public async Task LabelFilter_CombinesWithKinds_AndSearchMatchesLabelNames()
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedLabelsAsync(ct);
        await SeedDividendsAsync(day, ct);
        var client = new TransactionLogHttpClient(Client);
        IEnumerable<(TransactionKind, long)> Keys(TransactionHistoryPage page) => page.Items.Select(item => (item.Kind, item.EntryId));

        var cash = await client.GetItemsPage(641, new(day, day.AddDays(1), 100, Kinds: [TransactionKind.Cash], Labels: ["groceries", "Rent"]), ct);
        var rent = await client.GetItemsPage(641, new(day, day.AddDays(1), 100, Search: "RENT"), ct);
        var groceries = await client.GetItemsPage(641, new(day, day.AddDays(1), 100, Search: "groc"), ct);
        var dividendsWithLabels = await client.GetItemsPage(641,
            new(day, day.AddDays(1), 100, Kinds: [TransactionKind.Dividend], Search: "quarterly", Labels: ["groceries"]), ct);

        Assert.Equal([(TransactionKind.Cash, 3L), (TransactionKind.Cash, 2L), (TransactionKind.Cash, 1L)], Keys(cash));
        Assert.Equal([(TransactionKind.Cash, 2L)], Keys(rent));
        Assert.Equal([(TransactionKind.Cash, 3L), (TransactionKind.Bond, 2L), (TransactionKind.Investment, 2L), (TransactionKind.Cash, 1L)], Keys(groceries));
        Assert.Empty(dividendsWithLabels.Items);
        Assert.Null(dividendsWithLabels.NextCursor);
    }

    [Theory]
    [InlineData("api/TransactionLog/ItemsPage/999?start=2024-03-05&end=2024-03-06&labels=Groceries", HttpStatusCode.Forbidden)]
    [InlineData("api/TransactionLog/ItemsPage/641?start=2024-03-05&end=2024-03-06&labels=", HttpStatusCode.BadRequest)]
    [InlineData("api/TransactionLog/ItemsPage/641?start=2024-03-05&end=2024-03-06&labels=%20%20", HttpStatusCode.BadRequest)]
    [InlineData("api/TransactionLog/ItemsPage/641?start=2024-03-05&end=2024-03-06&labels=Groceries&labels=rent", HttpStatusCode.OK)]
    public async Task LabelsQuery_IsOwnerOnly_AndRejectsBlankNames(string url, HttpStatusCode expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedLabelsAsync(ct);

        Assert.Equal(expected, (await Client.GetAsync(url, ct)).StatusCode);
    }

    [Fact]
    public async Task LabelsQuery_RejectsTooManyOrTooLongNames()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedLabelsAsync(ct);
        const string range = "api/TransactionLog/ItemsPage/641?start=2024-03-05&end=2024-03-06";

        var tooMany = await Client.GetAsync(range + string.Concat(Enumerable.Range(0, 101).Select(i => $"&labels=L{i}")), ct);
        var tooLong = await Client.GetAsync(range + "&labels=" + new string('x', 201), ct);

        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }

    [Fact]
    public async Task Labels_ListsTheOwnersCashBondAndTradeLabels_OnlyOnceIgnoringCase()
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedLabelsAsync(ct);
        await SeedDividendsAsync(day, ct);
        var db = _database!.Context;
        // A catalog label nobody uses, and labels only user 999 carries (cash, bond, trade), are never offered to 641.
        var unused = new FinancialLabel { Name = "Unused" };
        var theirs = new FinancialLabel { Name = "Their secret" };
        db.FinancialLabels.AddRange(unused, theirs);
        (await db.CurrencyEntries.SingleAsync(e => e.EntryId == 99, ct)).Labels.Add(theirs);
        (await db.InvestmentTransactions.SingleAsync(t => t.EntryId == 97, ct)).Labels.Add(theirs);
        (await db.BondEntries.SingleAsync(e => e.EntryId == 98, ct)).Labels.Add(new FinancialLabel { Name = "Their bond label" });
        // A label only on a bond and one only on a trade prove those streams are read.
        (await db.BondEntries.SingleAsync(e => e.EntryId == 1, ct)).Labels.Add(new FinancialLabel { Name = "Bond only" });
        var tradeOnly = new FinancialLabel { Name = "Trade only" };
        db.FinancialLabels.Add(tradeOnly);
        (await db.InvestmentTransactions.SingleAsync(t => t.EntryId == 1, ct)).Labels.Add(tradeOnly);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        // "Groceries" (cash and trades) and "groceries" (bond 2) are one option.
        var names = await new TransactionLogHttpClient(Client).GetLabelNames(641, ct);

        Assert.Equal(["Bond only", "Groceries", "Rent", "Trade only"], names);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client.GetAsync("api/TransactionLog/Labels/999", ct)).StatusCode);
    }

    // On top of SeedHistoryAsync: the shared catalog label "Groceries" sits on owner 641's cash 1 and 3 and trade 2 and on
    // user 999's cash and trade; "Rent" on cash 2. A bond entry owns its label rows, so bond 2 and user 999's bond get their own.
    private async Task<DateTime> SeedLabelsAsync(CancellationToken ct)
    {
        var day = await SeedHistoryAsync(ct);
        var db = _database!.Context;
        var groceries = new FinancialLabel { Name = "Groceries" };
        var rent = new FinancialLabel { Name = "Rent" };
        db.FinancialLabels.AddRange(groceries, rent);
        foreach (var id in new long[] { 1, 3, 99 })
            (await db.CurrencyEntries.SingleAsync(e => e.EntryId == id, ct)).Labels = [groceries];
        (await db.CurrencyEntries.SingleAsync(e => e.EntryId == 2, ct)).Labels = [rent];
        foreach (var id in new long[] { 2, 97 })
            (await db.InvestmentTransactions.SingleAsync(t => t.EntryId == id, ct)).Labels = [groceries];
        (await db.BondEntries.SingleAsync(e => e.EntryId == 2, ct)).Labels = [new FinancialLabel { Name = "groceries" }];
        (await db.BondEntries.SingleAsync(e => e.EntryId == 98, ct)).Labels = [new FinancialLabel { Name = "Groceries" }];
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return day;
    }

    // Owner 641's payouts on the seeded day (one in PLN with a note, one in USD), one the day before and one of user 999.
    private async Task SeedDividendsAsync(DateTime day, CancellationToken ct)
    {
        var db = _database!.Context;
        var date = DateOnly.FromDateTime(day);
        db.DividendPayments.AddRange(
            new DividendPayment { Id = 1, UserId = 641, AssetListingId = 1, PaymentDate = date, Amount = 1.5m, Currency = "USD" },
            new DividendPayment { Id = 2, UserId = 641, AssetListingId = 1, PaymentDate = date, Amount = 2.25m, Currency = "PLN", Notes = "Quarterly payout" },
            new DividendPayment { Id = 3, UserId = 641, AssetListingId = 1, PaymentDate = date.AddDays(-1), Amount = 3m, Currency = "PLN" },
            new DividendPayment { Id = 4, UserId = 999, AssetListingId = 1, PaymentDate = date, Amount = 4m, Currency = "PLN" });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    // Every kind has entries 1 and 2 at the day's midnight, so the walk crosses id ties between all four streams.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(100)]
    public async Task ItemsPage_WalksTheUnionWithDividends_WithoutGapsOrDuplicates(int pageSize)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        await SeedDividendsAsync(day, ct);
        var client = new TransactionLogHttpClient(Client);
        var query = new TransactionLogQuery(day, day.AddDays(1), pageSize);

        List<TransactionHistoryItem> walked = [];
        TransactionLogCursor? cursor = null;
        for (var i = 0; ; i++)
        {
            Assert.True(i < 20, "Cursor did not advance.");
            var page = await client.GetItemsPage(641, query with { Cursor = cursor }, ct);
            Assert.True(page.Items.Count <= pageSize);
            walked.AddRange(page.Items);
            if ((cursor = page.NextCursor) is null)
                break;
        }

        Assert.Equal([
            (TransactionKind.Cash, 3L),
            (TransactionKind.Cash, 2L), (TransactionKind.Bond, 2L), (TransactionKind.Investment, 2L), (TransactionKind.Dividend, 2L),
            (TransactionKind.Cash, 1L), (TransactionKind.Bond, 1L), (TransactionKind.Investment, 1L), (TransactionKind.Dividend, 1L)],
            walked.Select(item => (item.Kind, item.EntryId)));
        var payout = Assert.IsType<DividendTransactionHistoryItem>(walked.Single(item => item.Kind == TransactionKind.Dividend && item.EntryId == 2));
        Assert.Equal(new DividendPaymentDto(2, 1, "Asset", "HIST", DateOnly.FromDateTime(day), 2.25m, "PLN", "Quarterly payout"), payout.Payment);
        Assert.Equal(day, payout.Date);
        // The dashboard card's open range reads the same merge.
        var latest = await client.GetItemsPage(641, TransactionLogQuery.Latest(9), ct);
        Assert.Equal(walked.Select(item => (item.Kind, item.EntryId)), latest.Items.Select(item => (item.Kind, item.EntryId)));
    }

    [Fact]
    public async Task Latest_StartsWithFutureDatedEntries_AndKeepsTheirRunningBalance()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedHistoryAsync(ct);
        var db = _database!.Context;
        var future = DateTime.UtcNow.Date.AddYears(2);
        db.CurrencyEntries.Add(new CashEntry(500, future, 10) { UserId = 641, CurrencyId = 0 });
        db.InvestmentTransactions.Add(new InvestmentTransaction { EntryId = 500, UserId = 641, AssetListingId = 1, TradeDate = DateOnly.FromDateTime(future).AddDays(1), Type = InvestmentTransactionType.Buy, Quantity = 1, UnitPrice = 2, Currency = "GBX" });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var latest = await new TransactionLogHttpClient(Client).GetItemsPage(641, TransactionLogQuery.Latest(3), ct);

        Assert.Equal([(TransactionKind.Investment, 500L), (TransactionKind.Cash, 500L), (TransactionKind.Cash, 3L)], latest.Items.Select(item => (item.Kind, item.EntryId)));
        Assert.Equal([18m, 8m], latest.Items.OfType<CurrencyTransactionHistoryItem>().Select(item => item.BalanceAfter));
        Assert.NotNull(latest.NextCursor);
    }

    [Theory]
    [InlineData(new[] { TransactionKind.Dividend }, null, null, new long[] { 2, 1 })]
    [InlineData(new[] { TransactionKind.Dividend }, "pln", null, new long[] { 2 })]
    [InlineData(new[] { TransactionKind.Cash, TransactionKind.Dividend }, "USD", null, new long[] { 1 })]
    [InlineData(null, null, "quarterly", new long[] { 2 })]
    [InlineData(null, null, "hist", new long[] { 2, 1 })]
    [InlineData(null, null, "asset", new long[] { 2, 1 })]
    [InlineData(new[] { TransactionKind.Cash }, null, null, new long[0])]
    public async Task DividendRows_AnswerTheKindCurrencyAndSearchFilters(TransactionKind[]? kinds, string? currency, string? search, long[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        await SeedDividendsAsync(day, ct);

        var page = await new TransactionLogHttpClient(Client).GetItemsPage(641,
            new(day, day.AddDays(1), 100, null, kinds, currency is null ? null : [currency], search), ct);

        Assert.Equal(expected, page.Items.OfType<DividendTransactionHistoryItem>().Select(item => item.EntryId));
    }

    [Fact]
    public async Task Currencies_IncludeTheDividendPayoutCurrencies()
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        var db = _database!.Context;
        db.DividendPayments.Add(new DividendPayment { Id = 5, UserId = 641, AssetListingId = 1, PaymentDate = DateOnly.FromDateTime(day), Amount = 1m, Currency = "CHF" });
        db.DividendPayments.Add(new DividendPayment { Id = 6, UserId = 999, AssetListingId = 1, PaymentDate = DateOnly.FromDateTime(day), Amount = 1m, Currency = "JPY" });
        await db.SaveChangesAsync(ct);

        Assert.Equal(["CHF", "PLN", "USD"], await new TransactionLogHttpClient(Client).GetCurrencies(641, ct));
    }

    // What the Transactions page does: a payout recorded through the dividend route shows up in the feed, and an edit or delete there is reflected.
    [Fact]
    public async Task DividendRecordedThroughTheOwnerRoute_AppearsInTheFeed_AndFollowsEditAndDelete()
    {
        var ct = TestContext.Current.CancellationToken;
        var day = await SeedHistoryAsync(ct);
        var dividends = new DividendPaymentHttpClient(Client);
        var log = new TransactionLogHttpClient(Client);
        var request = new DividendPaymentRequest { AssetListingId = 1, PaymentDate = DateOnly.FromDateTime(day), Amount = 7.5m, Currency = "USD" };
        var query = new TransactionLogQuery(day.AddDays(-5), day.AddDays(1), 100, Kinds: [TransactionKind.Dividend]);

        var id = await dividends.AddAsync(request, ct);

        var added = Assert.IsType<DividendTransactionHistoryItem>(Assert.Single((await log.GetItemsPage(641, query, ct)).Items));
        Assert.Equal((id, 7.5m, "USD", "HIST"), (added.EntryId, added.Payment.Amount, added.Payment.Currency, added.Payment.Ticker));

        request.PaymentDate = DateOnly.FromDateTime(day.AddDays(-2));
        request.Amount = 8m;
        await dividends.UpdateAsync(id, request, ct);
        var edited = Assert.IsType<DividendTransactionHistoryItem>(Assert.Single((await log.GetItemsPage(641, query, ct)).Items));
        Assert.Equal((8m, day.AddDays(-2)), (edited.Payment.Amount, edited.Date));

        await dividends.DeleteAsync(id, ct);
        Assert.Empty((await log.GetItemsPage(641, query, ct)).Items);
    }

    public override void Dispose()
    {
        _database?.Dispose();
        base.Dispose();
    }
}