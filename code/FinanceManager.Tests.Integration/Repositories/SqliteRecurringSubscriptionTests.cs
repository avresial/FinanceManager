using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Features.Labels.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Subscriptions per currency against a real schema, whose unique index covers user, merchant key, amount and currency.</summary>
[Trait("Category", "Integration")]
public sealed class SqliteRecurringSubscriptionTests : IDisposable
{
    private const int _userId = 7;
    private static readonly DateTime _today = new(2026, 7, 29, 0, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public SqliteRecurringSubscriptionTests()
    {
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
        context.Currencies.AddRange(DefaultCurrency.PLN, DefaultCurrency.USD);
        context.Users.Add(new UserDto { Id = _userId, Login = "tester", Password = "", CreationDate = _today });
        foreach (var month in Enumerable.Range(4, 4))
            foreach (var currencyId in new[] { DefaultCurrency.PLN.Id, DefaultCurrency.USD.Id })
                context.CurrencyEntries.Add(new CashEntry(0, new DateTime(2026, month, 9, 0, 0, 0, DateTimeKind.Utc), -10m)
                {
                    UserId = _userId,
                    CurrencyId = currencyId,
                    Description = "Cloudbox",
                    ContractorDetails = "Cloudbox"
                });
        context.SaveChanges();
    }

    [Fact]
    public async Task TheSameMerchantAndAmountInTwoCurrencies_AreStoredApart_AndASavedOnePassesItsStateOn()
    {
        var savedId = Guid.NewGuid();
        await using (var context = CreateContext())
        {
            context.RecurringSubscriptions.Add(new RecurringSubscription
            {
                Id = savedId,
                UserId = _userId,
                MerchantKey = "cloudbox",
                Name = "Cloudbox",
                ReferenceAmount = 10m,
                IsMuted = true
            });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var first = await Get();
        var unmuted = first.Single(x => x.PatternId != savedId);
        await using (var context = CreateContext())
            await new RecurringSubscriptionRepository(context).Update(
                _userId, unmuted.PatternId, new UpdateRecurringSubscription(false, false, false), TestContext.Current.CancellationToken);
        var second = await Get();

        Assert.Equal(["PLN", "USD"], first.Select(x => x.Currency).Order());
        Assert.All(first, x => Assert.True(x.IsMuted));
        Assert.Equal(first.ToDictionary(x => x.Currency, x => x.PatternId), second.ToDictionary(x => x.Currency, x => x.PatternId));
        Assert.Equal(unmuted.Currency, Assert.Single(second, x => !x.IsMuted).Currency);
        await using var check = CreateContext();
        Assert.Equal([("cloudbox", "PLN"), ("cloudbox", "USD")],
            (await check.RecurringSubscriptions.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken)).Select(x => (x.MerchantKey, x.Currency!)).Order());
    }

    [Fact]
    public async Task APriceChangeToTheAmountOfAnEndedPlan_KeepsBothRows_AndAFailedSaveChangesNeither()
    {
        // The active plan was charged 40 three times; the ended plan at 46 left the analysed history, its row did not.
        var activeId = await AddChargesAndRead(40m, 4, 5, 6);
        var endedId = await StoreEndedPlan();
        await AddCharges(46m, 7);
        await using (var context = CreateContext())
        {
            await context.RecurringSubscriptions.Where(x => x.Id == activeId)
                .ExecuteUpdateAsync(x => x.SetProperty(row => row.IsMuted, true), TestContext.Current.CancellationToken);
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_save BEFORE UPDATE ON RecurringSubscriptions WHEN CAST(NEW.ReferenceAmount AS REAL) = 46 BEGIN SELECT RAISE(ABORT, 'save failed'); END",
                TestContext.Current.CancellationToken);
        }

        await Assert.ThrowsAnyAsync<Exception>(Get);
        Assert.Equal([(activeId, 40m, true, false), (endedId, 46m, false, true)], await ReadStreambox());

        await using (var context = CreateContext())
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_save", TestContext.Current.CancellationToken);
        for (var read = 0; read < 2; read++)
        {
            var result = Assert.Single(await Get(), x => x.Name == "Streambox");

            Assert.Equal((activeId, 46m, true, false), (result.PatternId, result.LastAmount, result.IsMuted, result.IsCancelled));
            Assert.Equal([(activeId, 46m, true, false), (endedId, 46.01m, false, true)], await ReadStreambox());
        }
    }

    [Fact]
    public async Task ASubscriptionSplitBeforeThisRule_KeepsBothRowsAsTheyWere()
    {
        var (olderId, newerId) = (Guid.NewGuid(), Guid.NewGuid());
        await AddCharges(40m, 2, 3, 4);
        await AddCharges(46m, 5, 6, 7);
        await using (var context = CreateContext())
        {
            var older = Row(olderId, 40m, muted: false);
            older.IsCancelled = true;
            context.RecurringSubscriptions.AddRange(older, Row(newerId, 46m, muted: true));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        for (var read = 0; read < 2; read++)
        {
            var result = Assert.Single(await Get(), x => x.Name == "Streambox");

            Assert.Equal((newerId, true, false, 46m), (result.PatternId, result.IsMuted, result.IsCancelled, result.LastAmount));
            Assert.Equal([(olderId, 40m, false, true), (newerId, 46m, true, false)], await ReadStreambox());
        }
    }

    private async Task<Guid> AddChargesAndRead(decimal amount, params int[] months)
    {
        await AddCharges(amount, months);
        return Assert.Single(await Get(), x => x.Name == "Streambox").PatternId;
    }

    // Reads the plan while it is the only one, so its row gets the id it would have, then takes its charges out of the history.
    private async Task<Guid> StoreEndedPlan()
    {
        await using var context = CreateContext();
        var active = await context.RecurringSubscriptions.AsNoTracking().SingleAsync(x => x.MerchantKey == "streambox", TestContext.Current.CancellationToken);
        var charges = context.CurrencyEntries.Where(x => x.Description == "Streambox");
        await charges.ExecuteUpdateAsync(x => x.SetProperty(entry => entry.ValueChange, -46m), TestContext.Current.CancellationToken);
        await context.RecurringSubscriptions.Where(x => x.Id == active.Id).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        var endedId = Assert.Single(await Get(), x => x.Name == "Streambox").PatternId;
        await context.RecurringSubscriptions.Where(x => x.Id == endedId)
            .ExecuteUpdateAsync(x => x.SetProperty(row => row.IsCancelled, true), TestContext.Current.CancellationToken);
        await charges.ExecuteUpdateAsync(x => x.SetProperty(entry => entry.ValueChange, -40m), TestContext.Current.CancellationToken);
        context.RecurringSubscriptions.Add(active);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return endedId;
    }

    private async Task AddCharges(decimal amount, params int[] months)
    {
        await using var context = CreateContext();
        foreach (var month in months)
            context.CurrencyEntries.Add(new CashEntry(0, new DateTime(2026, month, 15, 0, 0, 0, DateTimeKind.Utc), -amount)
            {
                UserId = _userId,
                CurrencyId = DefaultCurrency.PLN.Id,
                Description = "Streambox",
                ContractorDetails = "Streambox"
            });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<List<(Guid Id, decimal Amount, bool IsMuted, bool IsCancelled)>> ReadStreambox()
    {
        await using var context = CreateContext();
        var rows = await context.RecurringSubscriptions.AsNoTracking().Where(x => x.MerchantKey == "streambox").ToListAsync(TestContext.Current.CancellationToken);
        return rows.OrderBy(x => x.ReferenceAmount).Select(x => (x.Id, x.ReferenceAmount!.Value, x.IsMuted, x.IsCancelled)).ToList();
    }

    private static RecurringSubscription Row(Guid id, decimal amount, bool muted) => new()
    {
        Id = id,
        UserId = _userId,
        MerchantKey = "streambox",
        Currency = "PLN",
        Name = "Streambox",
        ReferenceAmount = amount,
        IsMuted = muted
    };

    // Each call has its own context, as each request does.
    private async Task<List<RecurringTransactionResult>> Get()
    {
        await using var context = CreateContext();
        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.TodayUtc).Returns(_today);
        clock.Setup(x => x.UtcNow).Returns(_today);
        return await new RecurringTransactionDetectorService(
                new CashTransactionRepository(context), new RecurringSubscriptionRepository(context), Mock.Of<ICurrencyExchangeService>(), Mock.Of<IExchangeRateRepository>(), clock.Object)
            .GetRecurringTransactions(_userId, TestContext.Current.CancellationToken);
    }

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);

    public void Dispose() => _connection.Dispose();
}