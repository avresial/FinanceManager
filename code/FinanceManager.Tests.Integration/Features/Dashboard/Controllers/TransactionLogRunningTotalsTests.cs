using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Contracts.Transactions.Cash;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Dashboard.Controllers;

/// <summary>
/// The balance after each cash row and the position after each bond row on the Transactions feed: pooled ledger totals that stay
/// the same whatever the page size, filters or cursor, and follow a back-dated edit.
/// </summary>
[Trait("Category", "Integration")]
public class TransactionLogRunningTotalsTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _owner = 652;
    private static readonly DateTime _day = new(2024, 3, 5, 0, 0, 0, DateTimeKind.Utc);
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
    [InlineData(2)]
    [InlineData(100)]
    public async Task EveryPageShowsTheLedgerTotals_WhateverThePageSize(int pageSize)
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var walked = await WalkAsync(new TransactionLogQuery(_day, _day.AddDays(1), pageSize, Kinds: [TransactionKind.Cash, TransactionKind.Bond]), ct);

        // PLN: 100 before the range (entry 1), then -30 (2), +5 (3, same instant as 2) and -20 (5); USD 50 (4); bond units 10 (1) then +3 (2).
        Assert.Equal([
            ("Cash", 5L, 55m), ("Bond", 2L, 13m), ("Cash", 4L, 50m), ("Cash", 3L, 75m), ("Cash", 2L, 70m), ("Bond", 1L, 10m)], walked);
    }

    [Fact]
    public async Task SearchAndCurrencyFilters_DoNotChangeTheBalanceShown()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var walked = await WalkAsync(new TransactionLogQuery(_day, _day.AddDays(1), 1, Kinds: [TransactionKind.Cash], Currencies: ["PLN"], Search: "shop"), ct);

        // Entries 2 and 3 do not match "shop", yet still count towards entry 5's balance.
        Assert.Equal([("Cash", 5L, 55m)], walked);
    }

    [Theory]
    [InlineData(TransactionFlow.Out)]
    [InlineData(TransactionFlow.In)]
    public async Task DirectionFilter_DoesNotChangeTheTotalsShown(TransactionFlow direction)
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var walked = await WalkAsync(new TransactionLogQuery(_day, _day.AddDays(1), 1, Kinds: [TransactionKind.Cash, TransactionKind.Bond],
            Direction: direction), ct);

        // The rows of the other direction are hidden but still count towards every balance and position shown.
        List<(string, long, decimal?)> expected = direction == TransactionFlow.Out
            ? [("Cash", 5L, 55m), ("Cash", 2L, 70m)]
            : [("Bond", 2L, 13m), ("Cash", 4L, 50m), ("Cash", 3L, 75m), ("Bond", 1L, 10m)];
        Assert.Equal(expected, walked);
    }

    [Fact]
    public async Task NewestBalance_MatchesThePooledPosition_AndFollowsABackDatedEdit()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        var query = new TransactionLogQuery(_day, _day.AddDays(1), 100, Kinds: [TransactionKind.Cash], Currencies: ["PLN"]);
        var positions = await new CashTransactionRepository(_database!.Context).GetPositions(_owner, _day.AddDays(1), ct);
        Assert.Equal(positions.Single(p => p.PartitionId == DefaultCurrency.PLN.Id).Value, (await WalkAsync(query, ct))[0].Total);

        // Moving the -20 before the range drops it from the list, and every later balance moves with it.
        await new CashTransactionsHttpClient(Client).UpdateAsync(5, new UpdateCashEntryRequest(_day.AddDays(-2), -20m, "Corner shop", null), ct);

        Assert.Equal([("Cash", 3L, 55m), ("Cash", 2L, 50m)], await WalkAsync(query, ct));
    }

    private async Task<List<(string Kind, long EntryId, decimal? Total)>> WalkAsync(TransactionLogQuery query, CancellationToken ct)
    {
        var client = new TransactionLogHttpClient(Client);
        List<(string, long, decimal?)> walked = [];
        TransactionLogCursor? cursor = null;
        for (var i = 0; ; i++)
        {
            Assert.True(i < 20, "Cursor did not advance.");
            var page = await client.GetItemsPage(_owner, query with { Cursor = cursor }, ct);
            walked.AddRange(page.Items.Select(item => item switch
            {
                CurrencyTransactionHistoryItem cash => ("Cash", cash.EntryId, cash.BalanceAfter),
                BondTransactionHistoryItem bond => ("Bond", bond.EntryId, bond.PositionAfter),
                _ => (item.Kind.ToString(), item.EntryId, (decimal?)null)
            }));
            if ((cursor = page.NextCursor) is null)
                return walked;
        }
    }

    // The owner's PLN and USD cash and one bond, with an entry of each before the range; another owner's rows share the partitions.
    private async Task SeedAsync(CancellationToken ct)
    {
        var db = _database!.Context;
        db.Currencies.Add(DefaultCurrency.USD);
        db.CurrencyEntries.AddRange(
            new CashEntry(1, _day.AddDays(-1), 100) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Salary" },
            new CashEntry(2, _day.AddHours(1), -30) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Rent" },
            new CashEntry(3, _day.AddHours(1), 5) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Refund" },
            new CashEntry(4, _day.AddHours(2), 50) { UserId = _owner, CurrencyId = DefaultCurrency.USD.Id, Description = "Transfer" },
            new CashEntry(5, _day.AddHours(4), -20) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Corner shop" },
            new CashEntry(99, _day.AddHours(1), 1000) { UserId = 999, CurrencyId = DefaultCurrency.PLN.Id, Description = "Corner shop" });
        db.Set<BondDetails>().Add(new BondDetails("Bond name", "Issuer", DateOnly.FromDateTime(_day), DateOnly.FromDateTime(_day.AddYears(1)), []) { Id = 7 });
        db.BondEntries.AddRange(
            new BondEntry(1, _day, 10, 7) { UserId = _owner },
            new BondEntry(2, _day.AddHours(3), 3, 7) { UserId = _owner },
            new BondEntry(98, _day.AddHours(1), 500, 7) { UserId = 999 });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        Authorize("owner", _owner, UserRole.User);
    }
}