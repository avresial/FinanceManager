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