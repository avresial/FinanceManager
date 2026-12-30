using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Portfolio.Dividends.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public class TransactionLogSearchTests
{
    private static readonly DateTime _day = new(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("InMemory", "Currency")]
    [InlineData("InMemory", "Bond")]
    [InlineData("InMemory", "Investment")]
    [InlineData("Sqlite", "Currency")]
    [InlineData("Sqlite", "Bond")]
    [InlineData("Sqlite", "Investment")]
    [InlineData("PostgreSql", "Currency")]
    [InlineData("PostgreSql", "Bond")]
    [InlineData("PostgreSql", "Investment")]
    [InlineData("SqlServer", "Currency")]
    [InlineData("SqlServer", "Bond")]
    [InlineData("SqlServer", "Investment")]
    public async Task OwnerSearchAppliesRangeAndCursorBeforeTake(string provider, string stream)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        if (stream == "Currency")
        {
            context.CurrencyEntries.AddRange(
                new CashEntry(1, _day, 1) { UserId = 1, CurrencyId = 0, ContractorDetails = null },
                new CashEntry(2, _day, 1) { UserId = 1, CurrencyId = 0 },
                new CashEntry(3, _day, 1) { UserId = 1, CurrencyId = 0, ContractorDetails = "MiXeD shop" },
                new CashEntry(4, _day, 1) { UserId = 1, CurrencyId = 0, Description = "MIXED purchase" },
                new CashEntry(5, _day, 1) { UserId = 1, CurrencyId = 0, Description = "other" },
                new CashEntry(6, _day.AddDays(1), 1) { UserId = 1, CurrencyId = 0, Description = "mixed" },
                new CashEntry(7, _day, 1) { UserId = 999, CurrencyId = 0, Description = "mixed" });
        }
        else if (stream == "Bond")
        {
            context.Bonds.Add(new BondDetails("MiXeD Treasury", "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 });
            context.BondEntries.AddRange(
                new BondEntry(1, _day, 1, 99) { UserId = 1 }, new BondEntry(2, _day, 1, 99) { UserId = 1 },
                new BondEntry(3, _day, 1, 1) { UserId = 1 }, new BondEntry(4, _day, 1, 1) { UserId = 1 },
                new BondEntry(5, _day, 1, 99) { UserId = 1 }, new BondEntry(6, _day.AddDays(1), 1, 1) { UserId = 1 },
                new BondEntry(7, _day, 1, 1) { UserId = 999 });
        }
        else
        {
            context.AssetListings.AddRange(Listing(1, "MiXeD", "Other"), Listing(2, "OTHER", "MiXeD instrument"), Listing(3, "NONE", "Other"));
            context.InvestmentTransactions.AddRange(Trade(1, 1, 3), Trade(2, 2, 3), Trade(3, 1, 1), Trade(4, 1, 2), Trade(5, 1, 3), Trade(6, 1, 1, 1), Trade(7, 999, 1));
        }
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();
        Assert.Equal(new long[] { 4L, 3L }, await Page(context, stream, 2, null, " mIxEd "));
        Assert.Empty(await Page(context, stream, 2, 3, "mixed"));
        Assert.Empty(await Page(context, stream, 2, null, "absent"));
        Assert.Equal(new long[] { 5L, 4L, 3L, 2L, 1L }, await Page(context, stream, 10, null, "  "));
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task BondSearchMatchesEntryDescriptionCaseInsensitively(string provider)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        context.Bonds.Add(new BondDetails("Treasury", "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 });
        context.BondEntries.AddRange(
            new BondEntry(1, _day, 1, 1) { UserId = 1, Description = "Quarterly Top-Up" },
            new BondEntry(2, _day, 1, 1) { UserId = 1 },
            new BondEntry(3, _day, 1, 1) { UserId = 1, Description = "something else" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new long[] { 1L }, await Page(context, "Bond", 10, null, " top-up "));
        // The bond name still matches every entry of that bond.
        Assert.Equal(new long[] { 3L, 2L, 1L }, await Page(context, "Bond", 10, null, "treasury"));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task SearchTreatsWildcardCharactersLiterally(string provider)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        context.CurrencyEntries.AddRange(
            new CashEntry(1, _day, 1) { UserId = 1, CurrencyId = 0, Description = "100%_sale[one]" },
            new CashEntry(2, _day, 1) { UserId = 1, CurrencyId = 0, Description = "100xxsaleo" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new long[] { 1L }, await Page(context, "Currency", 10, null, "%_sale[one]"));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task CashSearchMatchesSelectedCurrencyCodesAndKeepsMissingCurrencyWithoutFilter(string provider)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        var ct = TestContext.Current.CancellationToken;
        context.Currencies.AddRange(DefaultCurrency.USD, new Currency(10, "eur", "€"), new Currency(11, "GBP", "£"));
        context.CurrencyEntries.AddRange(
            new CashEntry(1, _day, 1) { UserId = 1, CurrencyId = 10, ContractorDetails = "ACME%_shop" },
            new CashEntry(2, _day, 2) { UserId = 1, CurrencyId = 1, Description = "ACME%_shop" },
            new CashEntry(3, _day, 3) { UserId = 1, CurrencyId = 99, Description = "ACME%_shop" },
            new CashEntry(4, _day, 4) { UserId = 1, CurrencyId = 11, Description = "ACME%_shop" },
            new CashEntry(5, _day, 5) { UserId = 2, CurrencyId = 10, ContractorDetails = "ACME%_shop" });
        await context.SaveChangesAsync(ct);

        var repository = new CashTransactionRepository(context);
        var query = new OwnerHistoryQuery(_day, _day, 10, Currencies: [" eur ", "USD", "EUR"], Search: "%_shop");
        var selected = await repository.GetHistory(1, query, ct);
        Assert.Equal([(2L, "USD"), (1L, "eur")], selected.Select(x => (x.EntryId, x.Currency)));
        Assert.Equal("ACME%_shop", selected[1].ContractorDetails);
        Assert.Empty(await repository.GetHistory(1, query with { Currencies = ["NOK"] }, ct));
        var unfiltered = await repository.GetHistory(1, query with { Currencies = null }, ct);
        Assert.Equal([(4L, "GBP"), (3L, null), (2L, "USD"), (1L, "eur")], unfiltered.Select(x => (x.EntryId, x.Currency)));
        Assert.Equal([new OwnerRangeTotal("USD", 2m, 1), new OwnerRangeTotal("eur", 1m, 1)],
            (await repository.GetRangeTotals(1, query, ct)).OrderBy(x => x.Currency, StringComparer.Ordinal));
        Assert.Equal([DateOnly.FromDateTime(_day)], await repository.GetDays(1, query, ct));
        Assert.Equal([2L, 1L], (await repository.GetTopMovers(1, query, 10, ct)).Select(x => x.EntryId).OrderDescending());
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task BondSearchMatchesLiteralNamesAndKeepsEntriesThatMatchWithoutABond(string provider)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        var ct = TestContext.Current.CancellationToken;
        var pln = DefaultCurrency.PLN;
        context.Bonds.AddRange(
            new BondDetails("Treasury%_[A]", "Issuer", new(2026, 1, 1), new(2036, 1, 1), [], pln) { Id = 1 },
            new BondDetails("TreasuryxxA", "Issuer", new(2026, 1, 1), new(2036, 1, 1), [], pln) { Id = 2 });
        context.BondEntries.AddRange(
            new BondEntry(1, _day, 1, 1) { UserId = 1, Description = "Treasury%_[A]" },
            new BondEntry(2, _day, 2, 1) { UserId = 1 },
            new BondEntry(3, _day, 3, 99) { UserId = 1, Description = "Treasury%_[A]" },
            new BondEntry(4, _day, 4, 2) { UserId = 1 },
            new BondEntry(5, _day, 5, 1) { UserId = 2 });
        await context.SaveChangesAsync(ct);

        var repository = new BondTransactionRepository(context);
        var query = new OwnerHistoryQuery(_day, _day, 10, Search: " %_[a] ");
        var selected = await repository.GetHistory(1, query, ct);
        Assert.Equal([(3L, null, null), (2L, "Treasury%_[A]", "PLN"), (1L, "Treasury%_[A]", "PLN")],
            selected.Select(x => (x.EntryId, x.BondName, x.Currency)));
        query = query with { Currencies = ["pln"] };
        Assert.Equal([2L, 1L], (await repository.GetHistory(1, query, ct)).Select(x => x.EntryId));
        Assert.Equal([new OwnerRangeTotal("PLN", 3m, 2)], await repository.GetRangeTotals(1, query, ct));
        Assert.Equal([DateOnly.FromDateTime(_day)], await repository.GetDays(1, query, ct));
        Assert.Equal([2L, 1L], (await repository.GetTopMovers(1, query, 10, ct)).Select(x => x.EntryId));
    }

    [Fact]
    public async Task NullMetadataTextDoesNotMatchInMemory()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), builder => builder.EnableNullChecks(false)).Options;
        await using var context = new SearchContext(options);
        var ct = TestContext.Current.CancellationToken;
        context.Currencies.Add(new Currency(10, null!, "¤"));
        context.CurrencyEntries.Add(new CashEntry(1, _day, 1) { UserId = 1, CurrencyId = 10, Description = "match" });
        context.Bonds.Add(new BondDetails(null!, "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 });
        context.BondEntries.AddRange(new BondEntry(1, _day, 1, 1) { UserId = 1, Description = "match" },
            new BondEntry(2, _day, 1, 1) { UserId = 1 });
        await context.SaveChangesAsync(ct);

        var query = new OwnerHistoryQuery(_day, _day, 10, Search: "match");
        var cash = new CashTransactionRepository(context);
        Assert.Empty(await cash.GetHistory(1, query with { Currencies = ["USD"] }, ct));
        Assert.Null(Assert.Single(await cash.GetHistory(1, query, ct)).Currency);
        var bond = Assert.Single(await new BondTransactionRepository(context).GetHistory(1, query, ct));
        Assert.Equal(1L, bond.EntryId);
        Assert.Null(bond.BondName);
    }

    // Every entry gets its own label rows: a bond entry owns its labels (one-to-many), so rows cannot be shared across
    // streams or entries. Names repeat with different casing to prove the match is by name, case-insensitively; " Rent " is
    // stored padded, as the label catalog accepts it, and still matches the trimmed name the filter offers.
    [Theory]
    [InlineData("InMemory", "Currency")]
    [InlineData("InMemory", "Bond")]
    [InlineData("InMemory", "Investment")]
    [InlineData("Sqlite", "Currency")]
    [InlineData("Sqlite", "Bond")]
    [InlineData("Sqlite", "Investment")]
    [InlineData("PostgreSql", "Currency")]
    [InlineData("PostgreSql", "Bond")]
    [InlineData("PostgreSql", "Investment")]
    [InlineData("SqlServer", "Currency")]
    [InlineData("SqlServer", "Bond")]
    [InlineData("SqlServer", "Investment")]
    public async Task LabelFilterKeepsEntriesWithAnySelectedLabel_AndSearchMatchesLabelNames(string provider, string stream)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        (long Id, int UserId, string[] Labels)[] seed =
        [
            (1, 1, ["Groceries"]), (2, 1, [" Rent "]), (3, 1, ["GROCERIES", "Other"]), (4, 1, []), (5, 1, ["other"]), (6, 999, ["groceries"])
        ];
        static List<FinancialLabel> Labels(string[] names) => [.. names.Select(name => new FinancialLabel { Name = name })];
        if (stream == "Currency")
            context.CurrencyEntries.AddRange(seed.Select(e =>
                new CashEntry(e.Id, _day, 1) { UserId = e.UserId, CurrencyId = 0, Description = "shop", Labels = Labels(e.Labels) }));
        else if (stream == "Bond")
        {
            context.Bonds.Add(new BondDetails("Treasury", "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 });
            context.BondEntries.AddRange(seed.Select(e =>
                new BondEntry(e.Id, _day, 1, 1) { UserId = e.UserId, Description = "top-up", Labels = Labels(e.Labels) }));
        }
        else
        {
            context.AssetListings.Add(Listing(1, "ETF", "Index fund"));
            context.InvestmentTransactions.AddRange(seed.Select(e =>
            {
                var trade = Trade(e.Id, e.UserId, 1);
                trade.Labels = Labels(e.Labels);
                return trade;
            }));
        }
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();

        Assert.Equal(new long[] { 3L, 1L }, await Page(context, stream, 10, null, null, labels: ["groceries"]));
        Assert.Equal(new long[] { 3L, 2L, 1L }, await Page(context, stream, 10, null, null, labels: [" RENT ", "Groceries", "groceries"]));
        Assert.Empty(await Page(context, stream, 10, null, null, labels: ["absent"]));
        // The filter applies before Take and the cursor, so a page of one walks the selection without gaps.
        Assert.Equal(new long[] { 3L }, await Page(context, stream, 1, null, null, labels: ["Groceries"]));
        Assert.Equal(new long[] { 1L }, await Page(context, stream, 1, 3, null, labels: ["Groceries"]));
        // Search matches label names on top of the stream's own fields, and combines with the label filter.
        Assert.Equal(new long[] { 3L, 1L }, await Page(context, stream, 10, null, " rOCEr "));
        Assert.Equal(new long[] { 3L }, await Page(context, stream, 10, null, "groc", labels: ["Other"]));
        Assert.Equal(new long[] { 5L, 4L, 3L, 2L, 1L }, await Page(context, stream, 10, null, null, labels: ["  "]));
        Assert.Empty(context.ChangeTracker.Entries());
    }

    // Cash follows the sign of the amount and bonds the sign of the units change, so a zero entry is neither In nor Out;
    // a trade is In when it is a sale and Out when it is a purchase. The direction applies before the take and the cursor.
    [Theory]
    [InlineData("InMemory", "Currency")]
    [InlineData("InMemory", "Bond")]
    [InlineData("InMemory", "Investment")]
    [InlineData("Sqlite", "Currency")]
    [InlineData("Sqlite", "Bond")]
    [InlineData("Sqlite", "Investment")]
    [InlineData("PostgreSql", "Currency")]
    [InlineData("PostgreSql", "Bond")]
    [InlineData("PostgreSql", "Investment")]
    [InlineData("SqlServer", "Currency")]
    [InlineData("SqlServer", "Bond")]
    [InlineData("SqlServer", "Investment")]
    public async Task OwnerDirectionAppliesPerKindBeforeTakeAndCursor(string provider, string stream)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        decimal[] values = [5m, -3m, 0m, 1m, -2m];
        if (stream == "Currency")
        {
            context.CurrencyEntries.AddRange(values.Select((value, i) => new CashEntry(i + 1, _day, value) { UserId = 1, CurrencyId = 0 }));
            context.CurrencyEntries.AddRange(new CashEntry(6, _day, -1) { UserId = 999, CurrencyId = 0 }, new CashEntry(7, _day, 1) { UserId = 999, CurrencyId = 0 });
        }
        else if (stream == "Bond")
        {
            context.Bonds.Add(new BondDetails("Treasury", "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 });
            context.BondEntries.AddRange(values.Select((value, i) => new BondEntry(i + 1, _day, value, 1) { UserId = 1 }));
            context.BondEntries.AddRange(new BondEntry(6, _day, -1, 1) { UserId = 999 }, new BondEntry(7, _day, 1, 1) { UserId = 999 });
        }
        else
        {
            // Sales are entries 1 and 4, purchases 2, 3 and 5; user 999 has one of each.
            context.AssetListings.Add(Listing(1, "ABC", "Asset"));
            context.InvestmentTransactions.AddRange(
                Trade(1, 1, 1, type: InvestmentTransactionType.Sell), Trade(2, 1, 1), Trade(3, 1, 1),
                Trade(4, 1, 1, type: InvestmentTransactionType.Sell), Trade(5, 1, 1),
                Trade(6, 999, 1), Trade(7, 999, 1, type: InvestmentTransactionType.Sell));
        }
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();

        long[] expectedOut = stream == "Investment" ? [5L, 3L, 2L] : [5L, 2L];
        Assert.Equal(new long[] { 4L, 1L }, await Page(context, stream, 10, null, null, direction: TransactionFlow.In));
        Assert.Equal(expectedOut, await Page(context, stream, 10, null, null, direction: TransactionFlow.Out));
        Assert.Equal(new long[] { 5L, 4L, 3L, 2L, 1L }, await Page(context, stream, 10, null, null));
        // One row at a time, the cursor walks only the requested direction.
        Assert.Equal(new long[] { 5L }, await Page(context, stream, 1, null, null, direction: TransactionFlow.Out));
        Assert.Equal(new long[] { expectedOut[1] }, await Page(context, stream, 1, 5, null, direction: TransactionFlow.Out));
        Assert.Equal(new long[] { 1L }, await Page(context, stream, 1, 4, null, direction: TransactionFlow.In));
    }

    private static async Task<long[]> Page(AppDbContext context, string stream, int take, long? cursor, string? search,
        TransactionFlow? direction = null, string[]? labels = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var query = new OwnerHistoryQuery(_day, _day, take, cursor.HasValue ? new(_day, cursor.Value, false) : null,
            Search: search, Direction: direction, Labels: labels);
        return stream switch
        {
            "Currency" => [.. (await new CashTransactionRepository(context).GetHistory(1, query, ct)).Select(e => e.EntryId)],
            "Bond" => [.. (await new BondTransactionRepository(context).GetHistory(1, query, ct)).Select(e => e.EntryId)],
            _ => [.. (await new InvestmentTransactionRepository(context).GetHistoryByUser(1, query, ct)).Select(e => e.EntryId)]
        };
    }

    // The Top movers read ranks inside the database: per currency, the largest inflows and outflows by value, however many rows match.
    [Theory]
    [InlineData("InMemory", "Currency")]
    [InlineData("InMemory", "Bond")]
    [InlineData("InMemory", "Investment")]
    [InlineData("InMemory", "Dividend")]
    [InlineData("Sqlite", "Currency")]
    [InlineData("Sqlite", "Bond")]
    [InlineData("Sqlite", "Investment")]
    [InlineData("Sqlite", "Dividend")]
    [InlineData("PostgreSql", "Currency")]
    [InlineData("PostgreSql", "Bond")]
    [InlineData("PostgreSql", "Investment")]
    [InlineData("PostgreSql", "Dividend")]
    [InlineData("SqlServer", "Currency")]
    [InlineData("SqlServer", "Bond")]
    [InlineData("SqlServer", "Investment")]
    [InlineData("SqlServer", "Dividend")]
    public async Task TopMoversRankEachCurrencyByValueInTheDatabase(string provider, string stream)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        var ct = TestContext.Current.CancellationToken;
        var query = new OwnerHistoryQuery(_day, _day.AddDays(1), 0);
        IReadOnlyList<OwnerMover> movers;
        (long, decimal, decimal)[] expected;
        if (stream == "Currency")
        {
            context.CurrencyEntries.AddRange(
                new CashEntry(1, _day, 5) { UserId = 1, CurrencyId = 0 }, new CashEntry(2, _day, 50) { UserId = 1, CurrencyId = 0 },
                new CashEntry(3, _day, 20) { UserId = 1, CurrencyId = 0 }, new CashEntry(4, _day, -7) { UserId = 1, CurrencyId = 0 },
                new CashEntry(5, _day, -70) { UserId = 1, CurrencyId = 0 }, new CashEntry(6, _day, -9) { UserId = 1, CurrencyId = 0 },
                new CashEntry(7, _day, 1) { UserId = 1, CurrencyId = 1 }, new CashEntry(8, _day, 0) { UserId = 1, CurrencyId = 1 },
                new CashEntry(9, _day, 1000) { UserId = 999, CurrencyId = 0 }, new CashEntry(10, _day.AddDays(-1), 900) { UserId = 1, CurrencyId = 0 });
            await context.SaveChangesAsync(ct);
            movers = await new CashTransactionRepository(context).GetTopMovers(1, query, 2, ct);
            expected = [(2, 50, 50), (3, 20, 20), (5, -70, -70), (6, -9, -9), (7, 1, 1)];
        }
        else if (stream == "Bond")
        {
            // A cheap bond with more units ranks below a dear one with fewer: value is units times unit value.
            var pln = DefaultCurrency.PLN;
            context.Bonds.AddRange(
                new BondDetails("Cheap", "Issuer", new(2026, 1, 1), new(2036, 1, 1), [], pln, unitValue: 100m) { Id = 1 },
                new BondDetails("Dear", "Issuer", new(2026, 1, 1), new(2036, 1, 1), [], pln, unitValue: 1000m) { Id = 2 });
            context.BondEntries.AddRange(
                new BondEntry(1, _day, 3, 1) { UserId = 1 }, new BondEntry(2, _day, 1, 2) { UserId = 1 },
                new BondEntry(3, _day, 5, 1) { UserId = 1 }, new BondEntry(4, _day, -1, 2) { UserId = 1 },
                new BondEntry(5, _day, -2, 1) { UserId = 1 }, new BondEntry(6, _day, -9, 1) { UserId = 1 },
                new BondEntry(7, _day, 100, 99) { UserId = 1 }, new BondEntry(8, _day, 50, 2) { UserId = 999 });
            await context.SaveChangesAsync(ct);
            movers = await new BondTransactionRepository(context).GetTopMovers(1, query, 2, ct);
            expected = [(2, 1, 1000), (3, 5, 500), (6, -9, -900), (4, -1, -1000)];
        }
        else if (stream == "Investment")
        {
            context.AssetListings.Add(Listing(1, "CSPX", "iShares Core S&P 500"));
            context.InvestmentTransactions.AddRange(
                Priced(Trade(1, 1, 1, type: InvestmentTransactionType.Sell), 10, 2, fee: 1), Priced(Trade(2, 1, 1, type: InvestmentTransactionType.Sell), 100, 1),
                Priced(Trade(3, 1, 1), 5, 1, fee: 1), Priced(Trade(4, 1, 1), 50, 1), Priced(Trade(5, 1, 1), 1, 1),
                // A fee alone cannot rank, and a priced sale with negative net proceeds cannot rank as an outflow.
                Priced(Trade(6, 1, 1, type: InvestmentTransactionType.Sell), 4, 0, fee: 200),
                Priced(Trade(7, 1, 1, type: InvestmentTransactionType.Sell), 1, 3, currency: "USD"),
                Priced(Trade(8, 999, 1, type: InvestmentTransactionType.Sell), 1000, 1),
                Priced(Trade(9, 1, 1, type: InvestmentTransactionType.Sell), 1, 10, fee: 200));
            await context.SaveChangesAsync(ct);
            movers = await new InvestmentTransactionRepository(context).GetTopMoversByUser(1, query, 2, ct);
            expected = [(2, 100, 100), (1, 19, 19), (4, -50, -50), (3, -6, -6), (7, 3, 3)];
        }
        else
        {
            context.AssetListings.Add(Listing(1, "CSPX", "iShares Core S&P 500"));
            context.DividendPayments.AddRange(
                Dividend(1, 1, "PLN", 5m), Dividend(2, 1, "PLN", 15m), Dividend(3, 1, "PLN", 10m), Dividend(4, 1, "USD", 2m), Dividend(5, 999, "PLN", 100m));
            await context.SaveChangesAsync(ct);
            movers = await new DividendPaymentRepository(context).GetTopMovers(1, query, 2, ct);
            expected = [(2, 15, 15), (3, 10, 10), (4, 2, 2)];
        }

        Assert.Equal(expected.OrderBy(x => x.Item1), movers.Select(m => (m.EntryId, m.Amount, m.Value)).OrderBy(x => x.EntryId));
    }

    private static InvestmentTransaction Priced(InvestmentTransaction trade, decimal quantity, decimal unitPrice, decimal? fee = null, string currency = "PLN")
    {
        trade.Quantity = quantity;
        trade.UnitPrice = unitPrice;
        trade.Fee = fee;
        trade.Currency = currency;
        return trade;
    }

    private static DividendPayment Dividend(long id, int owner, string currency, decimal amount) => new()
    {
        Id = id,
        UserId = owner,
        AssetListingId = 1,
        PaymentDate = DateOnly.FromDateTime(_day),
        Currency = currency,
        Amount = amount
    };

    private static AssetListing Listing(long id, string ticker, string name) => new()
    {
        Id = id,
        Ticker = ticker,
        Asset = new Asset { Id = id, Name = name },
        ExchangeMic = "XWAR",
        ExchangeName = "Warsaw",
        TradingCurrency = "PLN"
    };

    private static InvestmentTransaction Trade(long id, int accountId, long listingId, int offset = 0,
        InvestmentTransactionType type = InvestmentTransactionType.Buy) => new()
        {
            EntryId = id,
            UserId = accountId == 999 ? 999 : 1,
            AssetListingId = listingId,
            TradeDate = DateOnly.FromDateTime(_day).AddDays(offset),
            Type = type,
            Quantity = 1,
            UnitPrice = 1,
            Currency = "PLN"
        };

    // Stable explicit IDs make the same ordering assertions usable on every provider.
    private sealed class SearchContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<CashEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondDetails>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<Asset>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<AssetListing>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<InvestmentTransaction>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<DividendPayment>().Property(e => e.Id).ValueGeneratedNever();
        }
    }

    // Relational cases own disposable databases. Foreign keys are disabled only in this fixture
    // so unrelated account/identity graphs do not obscure the repository query contract.
    private sealed class SearchDatabase(AppDbContext context, bool deleteDatabase) : IAsyncDisposable
    {
        public AppDbContext Context { get; } = context;

        public static async Task<SearchDatabase> Create(string provider)
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "InMemory") options.UseInMemoryDatabase(Guid.NewGuid().ToString());
            else if (provider == "Sqlite") options.UseSqlite("Data Source=:memory:;Foreign Keys=False");
            else
            {
                var connection = Environment.GetEnvironmentVariable($"FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION");
                Assert.SkipUnless(!string.IsNullOrWhiteSpace(connection), $"Set FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION for disposable {provider} tests.");
                var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connection };
                builder["Database"] = $"fm_search_{Guid.NewGuid():N}";
                if (provider == "PostgreSql") options.UseNpgsql(builder.ConnectionString);
                else options.UseSqlServer(builder.ConnectionString);
            }
            var context = new SearchContext(options.Options);
            if (provider == "Sqlite") await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
            await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            if (provider == "PostgreSql")
            {
                await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
                await context.Database.ExecuteSqlRawAsync("SET session_replication_role = replica", TestContext.Current.CancellationToken);
            }
            if (provider == "SqlServer")
                await context.Database.ExecuteSqlRawAsync("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL'", TestContext.Current.CancellationToken);
            return new SearchDatabase(context, provider is "PostgreSql" or "SqlServer");
        }

        public async ValueTask DisposeAsync()
        {
            if (deleteDatabase) await Context.Database.EnsureDeletedAsync(CancellationToken.None);
            await Context.DisposeAsync();
        }
    }
}