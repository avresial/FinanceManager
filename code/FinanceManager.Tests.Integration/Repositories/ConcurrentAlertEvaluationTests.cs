using FinanceManager.Application.Alerts.Models;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Alerts.Services.Conditions;
using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Alerts.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// What an alert evaluation saves when an edit or another evaluation came first, and that it is saved when nothing did. The same
/// scenarios run on every provider, on PostgreSQL and SQL Server in one disposable container each.
/// </summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class ConcurrentAlertEvaluationTests : IDisposable
{
    // Finer than the microseconds PostgreSQL stores.
    private static readonly DateTime _now = new DateTime(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc).AddTicks(1_234_567);
    private static readonly Guid _subscriptionId = Guid.NewGuid();

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private DbContextOptions<AppDbContext> _options = new();
    private int _userId;

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    public async Task AnOlderEvaluation_ErasesNothingNewer(string provider)
    {
        await UseLocal(provider);
        await OlderEvaluationDoesNotEraseANewerTrigger(firstCheck: true);
        await OlderEvaluationDoesNotEraseANewerTrigger(firstCheck: false);
        await OlderEvaluationDoesNotResolveANewerTrigger();
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    public async Task AnEvaluation_DoesNotUndoAnEditOrADelete(string provider)
    {
        await UseLocal(provider);
        await EvaluationDoesNotUndoAnEdit(Changed(8));
        await EvaluationDoesNotUndoAnEdit(Unchanged(8));
        await EvaluationOfADeletedAlertSavesNothing();
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    public async Task AnAlertUsedTwiceInOneScope_IsSavedEveryTime(string provider)
    {
        await UseLocal(provider);
        await EveryChangeInOneScopeIsSaved(one: false);
        await EveryChangeInOneScopeIsSaved(one: true);
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task EveryScenario_WorksOnADatabaseServer(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(ct), $"Docker is required for the {provider} alert test.");
        var containerName = $"fm-alert-evaluation-{Guid.NewGuid():N}";
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "PostgreSql")
                builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, ct), b => b.MigrationsAssembly("FinanceManager.Api")).UseOpenIddict();
            else
                builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, ct));
            await Use(builder);

            await OlderEvaluationDoesNotEraseANewerTrigger(firstCheck: true);
            await OlderEvaluationDoesNotEraseANewerTrigger(firstCheck: false);
            await OlderEvaluationDoesNotResolveANewerTrigger();
            await EvaluationDoesNotUndoAnEdit(Changed(8));
            await EvaluationDoesNotUndoAnEdit(Unchanged(8));
            await EvaluationOfADeletedAlertSavesNothing();
            await EveryChangeInOneScopeIsSaved(one: false);
            await EveryChangeInOneScopeIsSaved(one: true);
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }

    [Fact]
    public async Task OnTheInMemoryProvider_NothingIsSavedBetweenTheCheckAndTheSave()
    {
        await UseLocal("InMemory");
        var id = await AddAlert();
        await using var newerContext = new AppDbContext(_options);
        var newer = await Read(newerContext, id);
        var newerState = newer.GetTriggerState();
        newer.RecordTrigger(6m, "newer", _now);

        Task<bool>? newerSave = null;
        var whileSaving = new BeforeSave(async () =>
        {
            newerSave = new FinancialAlertRepository(newerContext).TrySaveTriggerState(newer, newerState, TestContext.Current.CancellationToken);
            // Long enough for the other save to finish if nothing holds it back.
            await Task.WhenAny(newerSave, Task.Delay(200, TestContext.Current.CancellationToken));
        });
        await using var olderContext = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(_options).AddInterceptors(whileSaving).Options);
        var older = await Read(olderContext, id);
        var olderState = older.GetTriggerState();
        older.LastTriggeredConditionFingerprint = "older";

        Assert.True(await new FinancialAlertRepository(olderContext).TrySaveTriggerState(older, olderState, TestContext.Current.CancellationToken));

        Assert.NotNull(newerSave);
        Assert.False(await newerSave);
        Assert.Equal("older", (await Get(id)).LastTriggeredConditionFingerprint);
    }

    public void Dispose() => _connection.Dispose();

    private async Task OlderEvaluationDoesNotEraseANewerTrigger(bool firstCheck)
    {
        var id = await AddAlert();
        if (!firstCheck) await Evaluate(Unchanged(6));

        // Reads the payments before the new price arrives and saves after it was reported.
        await Evaluate(Unchanged(7), whileReading: () => EvaluateOne(id, Changed(8)));

        var stored = await Get(id);
        Assert.Equal((AlertTriggerStatus.Triggered, 6m), (stored.LastStatus, stored.LastTriggeredValue));
        var next = Assert.Single(await Evaluate(Changed(8)));
        Assert.True(next.IsTriggered);
        Assert.Null(next.TriggeredAt);
    }

    private async Task OlderEvaluationDoesNotResolveANewerTrigger()
    {
        var id = await AddAlert();
        await Evaluate(Unchanged(6));
        await Evaluate(Changed(7));
        Assert.Equal(AlertTriggerStatus.Triggered, (await Get(id)).LastStatus);

        await Evaluate(Unchanged(8, 46m), whileReading: () => EvaluateOne(id, Changed(9, 46m, 52m)));

        Assert.Equal(AlertTriggerStatus.Triggered, (await Get(id)).LastStatus);
        Assert.Null(Assert.Single(await Evaluate(Changed(9, 46m, 52m))).TriggeredAt);
    }

    private async Task EvaluationDoesNotUndoAnEdit(RecurringTransactionResult evaluated)
    {
        var id = await AddAlert();
        await Evaluate(Unchanged(6));

        await Evaluate(evaluated, whileReading: async () =>
        {
            await using var context = new AppDbContext(_options);
            await CreateService(context, () => Unchanged(6)).UpdateAlertAsync(_userId, id, Edited(false, 25m), TestContext.Current.CancellationToken);
        });

        var stored = await Get(id);
        Assert.Equal(("Edited", false, 25m, AlertTriggerStatus.Healthy), (stored.Title, stored.IsEnabled, stored.Threshold, stored.LastStatus));
        // Turned off, it forgot its payments, and the evaluation from before that does not bring them back.
        Assert.Null(stored.LastTriggeredConditionFingerprint);
    }

    private async Task EvaluationOfADeletedAlertSavesNothing()
    {
        var id = await AddAlert();

        var outcomes = await Evaluate(Changed(7), whileReading: async () =>
        {
            await using var context = new AppDbContext(_options);
            Assert.True(await new FinancialAlertRepository(context).Delete(_userId, id, TestContext.Current.CancellationToken));
        });

        Assert.Single(outcomes);
        await using var after = new AppDbContext(_options);
        Assert.Empty(after.FinancialAlerts);
    }

    /// <summary>Create, edit and evaluate in one scope, where the context still holds dates finer than the database stores.</summary>
    private async Task EveryChangeInOneScopeIsSaved(bool one)
    {
        var ct = TestContext.Current.CancellationToken;
        await DeleteAlerts();
        await using var context = new AppDbContext(_options);
        var subscription = Changed(6);
        var service = CreateService(context, () => subscription);
        var id = (await service.CreateAlertAsync(
            _userId, new CreateFinancialAlert("Price", AlertType.SubscriptionPriceChange, AlertComparisonOperator.GreaterThan, 0m), ct)).Id;

        await FiresOnce(6m);
        Assert.NotNull(await service.UpdateAlertAsync(_userId, id, Edited(true, 20m), ct));
        Assert.False((await EvaluateHere()).IsTriggered);
        Assert.Equal(AlertTriggerStatus.Healthy, (await Get(id)).LastStatus);
        Assert.NotNull(await service.UpdateAlertAsync(_userId, id, Edited(true, 1m), ct));
        Assert.Null((await EvaluateHere()).TriggeredAt);
        Assert.Equal(AlertTriggerStatus.Triggered, (await Get(id)).LastStatus);

        subscription = Changed(7, 46m, 50m);
        await FiresOnce(4m);

        await service.SetEnabledAsync(_userId, id, false, ct);
        await service.SetEnabledAsync(_userId, id, true, ct);
        subscription = Changed(8, 50m, 57m);
        await FiresOnce(7m);

        async Task FiresOnce(decimal change)
        {
            Assert.NotNull((await EvaluateHere()).TriggeredAt);
            var stored = await Get(id);
            Assert.Equal((AlertTriggerStatus.Triggered, change), (stored.LastStatus, stored.LastTriggeredValue));
            Assert.Null((await EvaluateHere()).TriggeredAt);
        }

        async Task<AlertEvaluationOutcome> EvaluateHere() => one
            ? Assert.IsType<AlertEvaluationOutcome>(await service.EvaluateAlertAsync(_userId, id, ct))
            : Assert.Single(await service.EvaluateAlertsAsync(_userId, ct));
    }

    private Task UseLocal(string provider)
    {
        if (provider == "InMemory") return Use(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()));

        _connection.Open();
        return Use(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection));
    }

    private async Task Use(DbContextOptionsBuilder<AppDbContext> builder)
    {
        _options = builder.Options;
        await using var context = new AppDbContext(_options);
        // PostgreSQL gets the column types of the real migrations.
        if (context.Database.IsNpgsql()) await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        else await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var user = new UserDto { Login = "alerts", Password = "x", CreationDate = _now };
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        _userId = user.Id;
    }

    private async Task<Guid> AddAlert()
    {
        await DeleteAlerts();
        await using var context = new AppDbContext(_options);
        var alert = new FinancialAlert(_userId, "Price", AlertType.SubscriptionPriceChange, AlertComparisonOperator.GreaterThan, 0m);
        return (await new FinancialAlertRepository(context).Add(alert, TestContext.Current.CancellationToken)).Id;
    }

    private async Task DeleteAlerts()
    {
        await using var context = new AppDbContext(_options);
        context.FinancialAlerts.RemoveRange(context.FinancialAlerts);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<FinancialAlert> Get(Guid id)
    {
        await using var context = new AppDbContext(_options);
        return await Read(context, id);
    }

    private async Task<FinancialAlert> Read(AppDbContext context, Guid id) =>
        Assert.Single(await new FinancialAlertRepository(context).GetAlertsByUserId(_userId, TestContext.Current.CancellationToken), x => x.Id == id);

    private async Task<IReadOnlyList<AlertEvaluationOutcome>> Evaluate(RecurringTransactionResult subscription, Func<Task>? whileReading = null)
    {
        await using var context = new AppDbContext(_options);
        return await CreateService(context, () => subscription, whileReading).EvaluateAlertsAsync(_userId, TestContext.Current.CancellationToken);
    }

    private async Task EvaluateOne(Guid id, RecurringTransactionResult subscription)
    {
        await using var context = new AppDbContext(_options);
        var outcome = await CreateService(context, () => subscription).EvaluateAlertAsync(_userId, id, TestContext.Current.CancellationToken);
        Assert.NotNull(outcome?.TriggeredAt);
    }

    private FinancialAlertService CreateService(AppDbContext context, Func<RecurringTransactionResult> subscription, Func<Task>? whileReading = null)
    {
        var detector = new Mock<IRecurringTransactionDetectorService>();
        detector.Setup(x => x.GetRecurringTransactions(_userId, It.IsAny<CancellationToken>())).Returns(async () =>
        {
            if (whileReading is not null) await whileReading();
            return [subscription()];
        });
        return new FinancialAlertService(
            new FinancialAlertRepository(context), Mock.Of<ICashTransactionReader>(), Mock.Of<ICurrencyRepository>(), detector.Object,
            new FinancialAlertEvaluator([new SubscriptionPriceChangeConditionEvaluator()]),
            Mock.Of<IDateTimeProvider>(x => x.UtcNow == _now), NullLogger<FinancialAlertService>.Instance);
    }

    private static UpdateFinancialAlert Edited(bool isEnabled, decimal threshold) =>
        new("Edited", AlertType.SubscriptionPriceChange, isEnabled, AlertComparisonOperator.GreaterThan, threshold);

    private static RecurringTransactionResult Unchanged(int day, decimal price = 40m) => Changed(day, price, price);

    private static RecurringTransactionResult Changed(int day, decimal previous = 40m, decimal last = 46m) => new("Streambox", last)
    {
        PatternId = _subscriptionId,
        PreviousAmount = previous,
        LastAmount = last,
        LastChargeDate = new DateTime(2026, 7, day)
    };

    private sealed class BeforeSave(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}