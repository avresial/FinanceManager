using FinanceManager.Api.Migrations;
using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Features.Labels.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Moq;
using System.Data.Common;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Runs the migration on a disposable PostgreSQL and SQL Server that already hold subscriptions, up, down and up again.</summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class AddRecurringSubscriptionCurrencyMigrationTests
{
    private const string _previous = "DropFinancialAccounts";
    private const string _migration = "AddRecurringSubscriptionCurrency";
    private static readonly DateTime _today = new(2026, 7, 29, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string _longestMerchant = new('a', 300);

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task ExistingRowsKeepIdAndState_GetTheirCurrencyOnTheFirstRead_AndSurviveARollback(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(ct), $"Docker is required for the {provider} migration test.");
        var containerName = $"fm-subscription-currency-{Guid.NewGuid():N}";

        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "PostgreSql")
                builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            else
                builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            var options = builder.Options;
            await CreatePreviousSchema(options, ct);
            var userId = await SeedPayments(options, ct);

            // Rows as the previous version wrote them. PostgreSQL and SQL Server both allow several without an amount.
            var cloudbox = await InsertOldRow(options, userId, "cloudbox", 10m, muted: true, ct);
            var longest = await InsertOldRow(options, userId, _longestMerchant, 30m, muted: false, ct);
            var withoutAmount = await InsertOldRow(options, userId, "gymbox", null, muted: true, ct);
            var secondWithoutAmount = await InsertOldRow(options, userId, "gymbox", null, muted: false, ct);
            await Assert.ThrowsAnyAsync<DbException>(() => InsertOldRow(options, userId, "cloudbox", 10m, muted: false, ct));

            await Apply(options, up: true, ct);

            var migrated = await Rows(options, ct);
            Assert.Equal(new[] { cloudbox, longest, withoutAmount, secondWithoutAmount }.Order(), migrated.Select(x => x.Id).Order());
            Assert.All(migrated, x => Assert.Null(x.Currency));
            Assert.Equal([cloudbox, withoutAmount], migrated.Where(x => x.IsMuted).Select(x => x.Id).OrderBy(x => x != cloudbox));
            // A duplicate without a currency is still rejected.
            await Assert.ThrowsAnyAsync<DbException>(() => InsertOldRow(options, userId, "cloudbox", 10m, muted: false, ct));

            // The first read fills the currency and stores the second currency beside it, with the same state.
            var first = await Read(options, userId, ct);
            Assert.Equal(["PLN", "USD"], first.Where(x => x.Name == "Cloudbox").Select(x => x.Currency).Order());
            Assert.All(first.Where(x => x.Name == "Cloudbox"), x => Assert.True(x.IsMuted));
            Assert.Contains(first, x => x.PatternId == cloudbox);
            Assert.Equal((longest, "PLN"), Assert.Single(first.Where(x => x.Name == _longestMerchant).Select(x => (x.PatternId, x.Currency))));
            var filled = await Rows(options, ct);
            Assert.Equal([("cloudbox", "PLN"), ("cloudbox", "USD")], filled.Where(x => x.MerchantKey == "cloudbox").Select(x => (x.MerchantKey, x.Currency!)).Order());
            Assert.Equal((_longestMerchant, "PLN"), Assert.Single(filled.Where(x => x.Id == longest).Select(x => (x.MerchantKey, x.Currency!))));
            Assert.Equal(Ids(first), Ids(await Read(options, userId, ct)));

            await AssertADuplicateIsRejectedOrRecovered(options, filled.First(x => x.MerchantKey == "cloudbox"), ct);

            // Two rows now differ only by currency. Rolling back keeps both, and the next upgrade works.
            await Apply(options, up: false, ct);
            Assert.Equal(filled.Count, await Count(options, "", ct));
            Assert.Equal(1, await Count(options, """ WHERE "MerchantKey" = 'cloudbox' AND "ReferenceAmount" = 10""", ct));
            Assert.Equal(1, await Count(options, """ WHERE "MerchantKey" = 'cloudbox' AND "ReferenceAmount" IS NULL""", ct));
            await Apply(options, up: true, ct);
            Assert.Equal(
                filled.Select(x => (x.Id, x.IsMuted, x.IsCancelled, x.IsFlaggedForReview)).Order(),
                (await Rows(options, ct)).Select(x => (x.Id, x.IsMuted, x.IsCancelled, x.IsFlaggedForReview)).Order());
            Assert.Equal(2, (await Read(options, userId, ct)).Count(x => x.Name == "Cloudbox" && x.IsMuted));
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }

    private static async Task AssertADuplicateIsRejectedOrRecovered(DbContextOptions<AppDbContext> options, RecurringSubscription stored, CancellationToken ct)
    {
        RecurringSubscription Copy(Guid id) => new()
        {
            Id = id,
            UserId = stored.UserId,
            MerchantKey = stored.MerchantKey,
            Currency = stored.Currency,
            Name = stored.Name,
            ReferenceAmount = stored.ReferenceAmount
        };

        // Another id for the same subscription is an error; the same id means a parallel read stored it first.
        await using (var context = new AppDbContext(options))
            await Assert.ThrowsAsync<DbUpdateException>(() => new RecurringSubscriptionRepository(context).Save([Copy(Guid.NewGuid())], ct));
        await using (var context = new AppDbContext(options))
            await new RecurringSubscriptionRepository(context).Save([Copy(stored.Id)], ct);
        Assert.Single(await Rows(options, ct), x => (x.MerchantKey, x.Currency) == (stored.MerchantKey, stored.Currency));
    }

    // The migration history starts with PostgreSQL-only DDL, so SQL Server cannot replay it: it gets the current model, and this
    // migration's Down takes it back.
    private static async Task CreatePreviousSchema(DbContextOptions<AppDbContext> options, CancellationToken ct)
    {
        await using var context = new AppDbContext(options);
        if (context.Database.IsNpgsql())
        {
            await context.GetService<IMigrator>().MigrateAsync(_previous, ct);
            return;
        }

        await context.Database.EnsureCreatedAsync(ct);
        await Apply(options, up: false, ct);
    }

    private static async Task Apply(DbContextOptions<AppDbContext> options, bool up, CancellationToken ct)
    {
        await using var context = new AppDbContext(options);
        if (context.Database.IsNpgsql())
        {
            await context.GetService<IMigrator>().MigrateAsync(up ? _migration : _previous, ct);
            return;
        }

        var migration = new AddRecurringSubscriptionCurrency { ActiveProvider = context.Database.ProviderName! };
        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(up ? migration.UpOperations : migration.DownOperations))
            await context.Database.ExecuteSqlRawAsync(command.CommandText, ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task<int> SeedPayments(DbContextOptions<AppDbContext> options, CancellationToken ct)
    {
        await using var context = new AppDbContext(options);
        foreach (var currency in new[] { DefaultCurrency.PLN, DefaultCurrency.USD })
            if (!await context.Currencies.AnyAsync(x => x.Id == currency.Id, ct))
                context.Currencies.Add(new Currency(currency.Id, currency.ShortName, currency.Symbol));
        // The key is database generated on SQL Server.
        var user = new UserDto { Login = "subscriptions", Password = "x", CreationDate = _today };
        context.Users.Add(user);
        await context.SaveChangesAsync(ct);

        foreach (var month in Enumerable.Range(4, 4))
        {
            AddPayment(month, DefaultCurrency.PLN.Id, -10m, "Cloudbox");
            AddPayment(month, DefaultCurrency.USD.Id, -10m, "Cloudbox");
            AddPayment(month, DefaultCurrency.PLN.Id, -30m, _longestMerchant);
        }
        await context.SaveChangesAsync(ct);
        return user.Id;

        void AddPayment(int month, int currencyId, decimal amount, string merchant) =>
            context.CurrencyEntries.Add(new CashEntry(0, new DateTime(2026, month, 9, 0, 0, 0, DateTimeKind.Utc), amount)
            {
                UserId = user.Id,
                CurrencyId = currencyId,
                Description = merchant
            });
    }

    // Plain SQL without the currency: the current model no longer describes the previous schema.
    private static async Task<Guid> InsertOldRow(
        DbContextOptions<AppDbContext> options, int userId, string merchantKey, decimal? amount, bool muted, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var context = new AppDbContext(options);
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO "RecurringSubscriptions" ("Id", "UserId", "MerchantKey", "Name", "ReferenceAmount", "IsMuted", "IsCancelled", "IsFlaggedForReview")
            VALUES ({id}, {userId}, {merchantKey}, {merchantKey}, {amount}, {muted}, {false}, {true})
            """, ct);
        return id;
    }

    private static async Task<int> Count(DbContextOptions<AppDbContext> options, string where, CancellationToken ct)
    {
        await using var context = new AppDbContext(options);
        await context.Database.OpenConnectionAsync(ct);
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"""SELECT COUNT(*) FROM "RecurringSubscriptions"{where}""";
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<List<RecurringSubscription>> Rows(DbContextOptions<AppDbContext> options, CancellationToken ct)
    {
        await using var context = new AppDbContext(options);
        return await context.RecurringSubscriptions.AsNoTracking().ToListAsync(ct);
    }

    private static async Task<List<RecurringTransactionResult>> Read(DbContextOptions<AppDbContext> options, int userId, CancellationToken ct)
    {
        await using var context = new AppDbContext(options);
        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.TodayUtc).Returns(_today);
        clock.Setup(x => x.UtcNow).Returns(_today);
        return await new RecurringTransactionDetectorService(
                new CashTransactionRepository(context), new RecurringSubscriptionRepository(context),
                Mock.Of<ICurrencyExchangeService>(), Mock.Of<IExchangeRateRepository>(), clock.Object)
            .GetRecurringTransactions(userId, ct);
    }

    private static IEnumerable<(Guid, string)> Ids(IEnumerable<RecurringTransactionResult> results) =>
        results.Select(x => (x.PatternId, x.Currency)).Order();
}