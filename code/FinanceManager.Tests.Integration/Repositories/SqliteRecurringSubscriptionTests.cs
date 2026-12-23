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
    public async Task APriceChange_KeepsTheOldRow_AndReplacesTheOneAlreadySavedForTheNewPrice()
    {
        var (olderId, newerId) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var context = CreateContext())
        {
            foreach (var month in Enumerable.Range(2, 6))
                context.CurrencyEntries.Add(new CashEntry(0, new DateTime(2026, month, 15, 0, 0, 0, DateTimeKind.Utc), month < 5 ? -40m : -46m)
                {
                    UserId = _userId,
                    CurrencyId = DefaultCurrency.PLN.Id,
                    Description = "Streambox",
                    ContractorDetails = "Streambox"
                });
            context.RecurringSubscriptions.AddRange(Row(olderId, 40m, muted: true), Row(newerId, 46m, muted: false));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        for (var read = 0; read < 2; read++)
        {
            var result = Assert.Single(await Get(), x => x.Name == "Streambox");

            Assert.Equal((olderId, true, 46m), (result.PatternId, result.IsMuted, result.LastAmount));
            await using var check = CreateContext();
            var row = await check.RecurringSubscriptions.SingleAsync(x => x.MerchantKey == "streambox", TestContext.Current.CancellationToken);
            Assert.Equal((olderId, 46m, true), (row.Id, row.ReferenceAmount!.Value, row.IsMuted));
        }
    }

    [Fact]
    public async Task DeletingARowThatAParallelRequestAlreadyDeleted_StillDeletesTheOthers()
    {
        await using var first = CreateContext();
        first.RecurringSubscriptions.AddRange(Row(Guid.NewGuid(), 46m, muted: false), Row(Guid.NewGuid(), 52m, muted: false));
        await first.SaveChangesAsync(TestContext.Current.CancellationToken);
        await using var second = CreateContext();
        var firstRepository = new RecurringSubscriptionRepository(first);
        var secondRepository = new RecurringSubscriptionRepository(second);
        var firstRows = await firstRepository.GetAll(_userId, TestContext.Current.CancellationToken);
        var secondRows = await secondRepository.GetAll(_userId, TestContext.Current.CancellationToken);

        await firstRepository.Delete([firstRows.Single(x => x.ReferenceAmount == 46m)], TestContext.Current.CancellationToken);
        await secondRepository.Delete(secondRows, TestContext.Current.CancellationToken);

        await using var check = CreateContext();
        Assert.Empty(await check.RecurringSubscriptions.ToListAsync(TestContext.Current.CancellationToken));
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