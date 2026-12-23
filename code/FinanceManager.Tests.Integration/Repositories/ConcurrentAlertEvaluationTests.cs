using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Alerts.Services.Conditions;
using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Alerts.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>An alert evaluation that takes long and saves after an edit or another evaluation did.</summary>
[Trait("Category", "Integration")]
public sealed class ConcurrentAlertEvaluationTests : IDisposable
{
    private const int _userId = 1;
    private static readonly DateTime _now = new(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid _subscriptionId = Guid.NewGuid();

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly string _inMemoryName = Guid.NewGuid().ToString();

    public ConcurrentAlertEvaluationTests() => _connection.Open();

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AnOlderEvaluation_DoesNotEraseANewerTrigger(bool sqlite, bool firstCheck)
    {
        var id = await AddAlert(sqlite);
        if (!firstCheck) await Evaluate(sqlite, Unchanged(6));

        // Reads the payments before the new price arrives and saves after it was reported.
        await Evaluate(sqlite, Unchanged(7), whileReading: () => EvaluateOne(sqlite, id, Changed(8)));

        var stored = await Get(sqlite, id);
        Assert.Equal((AlertTriggerStatus.Triggered, 6m), (stored.LastStatus, stored.LastTriggeredValue));
        var next = Assert.Single(await Evaluate(sqlite, Changed(8)));
        Assert.True(next.IsTriggered);
        Assert.Null(next.TriggeredAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnOlderEvaluation_DoesNotResolveANewerTrigger(bool sqlite)
    {
        var id = await AddAlert(sqlite);
        await Evaluate(sqlite, Unchanged(6));
        await Evaluate(sqlite, Changed(7));
        Assert.Equal(AlertTriggerStatus.Triggered, (await Get(sqlite, id)).LastStatus);

        await Evaluate(sqlite, Unchanged(8, 46m), whileReading: () => EvaluateOne(sqlite, id, Changed(9, 46m, 52m)));

        Assert.Equal(AlertTriggerStatus.Triggered, (await Get(sqlite, id)).LastStatus);
        Assert.Null(Assert.Single(await Evaluate(sqlite, Changed(9, 46m, 52m))).TriggeredAt);
    }

    [Theory]
    [InlineData(true, 8)]
    [InlineData(true, 7)]
    [InlineData(false, 8)]
    [InlineData(false, 7)]
    public async Task AnEvaluation_DoesNotUndoAnEdit(bool sqlite, int day)
    {
        var id = await AddAlert(sqlite);
        await Evaluate(sqlite, Unchanged(6));

        await Evaluate(sqlite, day == 8 ? Changed(day) : Unchanged(day), whileReading: async () =>
        {
            await using var context = CreateContext(sqlite);
            await CreateService(context, Unchanged(6)).UpdateAlertAsync(
                _userId, id, new UpdateFinancialAlert("Edited", AlertType.SubscriptionPriceChange, false, AlertComparisonOperator.GreaterThan, 25m),
                TestContext.Current.CancellationToken);
        });

        var stored = await Get(sqlite, id);
        Assert.Equal(("Edited", false, 25m, AlertTriggerStatus.Healthy), (stored.Title, stored.IsEnabled, stored.Threshold, stored.LastStatus));
        // Turned off, it forgot its payments, and the evaluation from before that does not bring them back.
        Assert.Null(stored.LastTriggeredConditionFingerprint);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEvaluationOfADeletedAlert_SavesNothing(bool sqlite)
    {
        var id = await AddAlert(sqlite);

        var outcomes = await Evaluate(sqlite, Changed(7), whileReading: async () =>
        {
            await using var context = CreateContext(sqlite);
            Assert.True(await new FinancialAlertRepository(context).Delete(_userId, id, TestContext.Current.CancellationToken));
        });

        Assert.Single(outcomes);
        await using var after = CreateContext(sqlite);
        Assert.Empty(after.FinancialAlerts);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<Guid> AddAlert(bool sqlite)
    {
        await using var context = CreateContext(sqlite);
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        if (sqlite) await context.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF", TestContext.Current.CancellationToken);
        var alert = new FinancialAlert(_userId, "Price", AlertType.SubscriptionPriceChange, AlertComparisonOperator.GreaterThan, 0m);
        return (await new FinancialAlertRepository(context).Add(alert, TestContext.Current.CancellationToken)).Id;
    }

    private async Task<FinancialAlert> Get(bool sqlite, Guid id)
    {
        await using var context = CreateContext(sqlite);
        return Assert.IsType<FinancialAlert>(await new FinancialAlertRepository(context).GetById(_userId, id, TestContext.Current.CancellationToken));
    }

    private async Task<IReadOnlyList<FinanceManager.Application.Alerts.Models.AlertEvaluationOutcome>> Evaluate(
        bool sqlite, RecurringTransactionResult subscription, Func<Task>? whileReading = null)
    {
        await using var context = CreateContext(sqlite);
        return await CreateService(context, subscription, whileReading).EvaluateAlertsAsync(_userId, TestContext.Current.CancellationToken);
    }

    private async Task EvaluateOne(bool sqlite, Guid id, RecurringTransactionResult subscription)
    {
        await using var context = CreateContext(sqlite);
        var outcome = await CreateService(context, subscription).EvaluateAlertAsync(_userId, id, TestContext.Current.CancellationToken);
        Assert.NotNull(outcome?.TriggeredAt);
    }

    private static FinancialAlertService CreateService(AppDbContext context, RecurringTransactionResult subscription, Func<Task>? whileReading = null)
    {
        var detector = new Mock<IRecurringTransactionDetectorService>();
        detector.Setup(x => x.GetRecurringTransactions(_userId, It.IsAny<CancellationToken>())).Returns(async () =>
        {
            if (whileReading is not null) await whileReading();
            return [subscription];
        });
        return new FinancialAlertService(
            new FinancialAlertRepository(context), Mock.Of<ICashTransactionReader>(), Mock.Of<ICurrencyRepository>(), detector.Object,
            new FinancialAlertEvaluator([new SubscriptionPriceChangeConditionEvaluator()]),
            Mock.Of<IDateTimeProvider>(x => x.UtcNow == _now), NullLogger<FinancialAlertService>.Instance);
    }

    private AppDbContext CreateContext(bool sqlite)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        return new AppDbContext((sqlite ? options.UseSqlite(_connection) : options.UseInMemoryDatabase(_inMemoryName)).Options);
    }

    private static RecurringTransactionResult Unchanged(int day, decimal price = 40m) => Changed(day, price, price);

    private static RecurringTransactionResult Changed(int day, decimal previous = 40m, decimal last = 46m) => new("Streambox", last)
    {
        PatternId = _subscriptionId,
        PreviousAmount = previous,
        LastAmount = last,
        LastChargeDate = new DateTime(2026, 7, day)
    };
}