using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Alerts.Services.Conditions;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Alerts.Repositories;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class BoundedAlertHistoryTests
{
    private static readonly DateTime _now = new DateTime(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc).AddTicks(1234560);

    [Theory]
    [InlineData("InMemory")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Evaluation_PagesMatchingOutflowsAndPreservesDrillDownAndTriggerState(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var options = new DbContextOptionsBuilder<AppDbContext>();
        if (provider == "InMemory")
            options.UseInMemoryDatabase(Guid.NewGuid().ToString());
        else
        {
            Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), $"Docker is required for the {provider} alert test.");
            if (provider == "PostgreSql") options.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct));
            else options.UseSqlServer(await SharedDatabaseServers.NewSqlServerDatabase(ct));
        }

        await using var db = new AppDbContext(options.Options);
        await db.Database.EnsureCreatedAsync(ct);
        var owner = new UserDto { Login = "owner", Password = "x", CreationDate = _now };
        var other = new UserDto { Login = "other", Password = "x", CreationDate = _now };
        var pln = new Currency(101, "PLN", "zł");
        var usd = new Currency(102, "USD", "$");
        var target = new FinancialLabel { Name = "Target" };
        var unrelated = new FinancialLabel { Name = "Unrelated" };
        db.AddRange(owner, other, pln, usd, target, unrelated);
        await db.SaveChangesAsync(ct);

        var monthStart = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var weekStart = _now.Date.AddDays(-7);
        var tied = Enumerable.Range(1, 501)
            .Select(i => Entry(owner.Id, pln.Id, _now, -10m, $"Tied {i}", target, unrelated)).ToArray();
        var firstOfMonth = Entry(owner.Id, pln.Id, monthStart, -10m, "First of month", target);
        var below = Entry(owner.Id, usd.Id, _now, -49.99m, "Below");
        var equal = Entry(owner.Id, usd.Id, _now, -50m, "Equal");
        var above = Entry(owner.Id, usd.Id, weekStart, -50.01m, "Above");
        var otherCurrency = Entry(owner.Id, usd.Id, _now, -1m, "Wrong currency for category", target);
        db.CurrencyEntries.AddRange(tied);
        db.CurrencyEntries.AddRange(firstOfMonth, below, equal, above, otherCurrency,
            Entry(owner.Id, pln.Id, monthStart.AddMicroseconds(-1), -100m, "Previous month", target),
            Entry(owner.Id, pln.Id, _now.AddMicroseconds(1), -100m, "Future", target),
            Entry(owner.Id, pln.Id, _now, 100m, "Refund", target),
            Entry(owner.Id, pln.Id, _now, 0m, "Zero", target),
            Entry(owner.Id, pln.Id, _now, -100m, "Wrong label", unrelated),
            Entry(owner.Id, usd.Id, weekStart.AddMicroseconds(-1), -100m, "Before the week"),
            Entry(owner.Id, usd.Id, _now.AddMicroseconds(1), -100m, "Future large outflow"),
            Entry(owner.Id, usd.Id, _now, 100m, "Income"),
            Entry(other.Id, pln.Id, _now, -100m, "Other owner's category", target),
            Entry(other.Id, usd.Id, _now, -100m, "Other owner's large outflow"));
        var category = new FinancialAlert(owner.Id, "Category", AlertType.CategorySpending, AlertComparisonOperator.GreaterThan,
            100m, currencyId: pln.Id, labelId: target.Id, labelName: unrelated.Name)
        { CreatedAt = _now };
        var large = new FinancialAlert(owner.Id, "Large", AlertType.LargeTransaction, AlertComparisonOperator.GreaterThan,
            50m, AlertEvaluationPeriod.Last7Days, usd.Id)
        { CreatedAt = _now };
        db.FinancialAlerts.AddRange(category, large);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var cash = new CashTransactionRepository(db);
        var service = new FinancialAlertService(new FinancialAlertRepository(db), cash, new CurrencyRepository(db),
            Mock.Of<IRecurringTransactionDetectorService>(),
            new FinancialAlertEvaluator([new CategorySpendingConditionEvaluator(), new LargeTransactionConditionEvaluator()]),
            Mock.Of<IDateTimeProvider>(clock => clock.UtcNow == _now), NullLogger<FinancialAlertService>.Instance);

        var outcomes = await service.EvaluateAlertsAsync(owner.Id, ct);
        var categoryOutcome = Assert.Single(outcomes, o => o.AlertId == category.Id);
        var expectedIds = tied.Select(e => e.EntryId).OrderDescending().Append(firstOfMonth.EntryId).ToArray();
        Assert.Equal(5020m, categoryOutcome.CurrentValue);
        Assert.Equal(expectedIds.Length, categoryOutcome.OccurrenceCount);
        Assert.Equal(expectedIds.Take(5), categoryOutcome.MatchingTransactions!.Select(t => t.EntryId));
        Assert.Equal(_now, categoryOutcome.TriggeredAt);
        var largeOutcome = Assert.Single(outcomes, o => o.AlertId == large.Id);
        var reference = Assert.Single(largeOutcome.MatchingTransactions!);
        Assert.Equal(above.EntryId, reference.EntryId);
        Assert.Equal(weekStart, reference.PostingDate);
        Assert.Equal(50.01m, largeOutcome.CurrentValue);
        Assert.Equal("USD", largeOutcome.Context["CurrencyCode"]);
        Assert.Equal(_now, largeOutcome.TriggeredAt);

        var manual = await service.EvaluateAlertAsync(owner.Id, category.Id, ct, includeAllMatchingTransactions: true);
        Assert.NotNull(manual);
        Assert.Equal(expectedIds, manual.MatchingTransactions!.Select(t => t.EntryId));
        Assert.Equal(categoryOutcome.ConditionFingerprint, manual.ConditionFingerprint);
        Assert.True(manual.IsSuppressed);
        var stored = await db.FinancialAlerts.AsNoTracking().ToDictionaryAsync(a => a.Id, ct);
        Assert.All(outcomes, o => Assert.Equal(o.ConditionFingerprint, stored[o.AlertId].LastTriggeredConditionFingerprint));
        Assert.All(await service.EvaluateAlertsAsync(owner.Id, ct), o => Assert.True(o.IsSuppressed));

        var history = new OwnerHistoryQuery(weekStart, _now, 20);
        await Matches(AlertComparisonOperator.GreaterThan, above);
        await Matches(AlertComparisonOperator.GreaterThanOrEqual, equal, above);
        await Matches(AlertComparisonOperator.LessThan, below, otherCurrency);
        await Matches(AlertComparisonOperator.LessThanOrEqual, equal, below, otherCurrency);
        await Matches(AlertComparisonOperator.Equal, equal);
        await Matches(AlertComparisonOperator.NotEqual, below, above, otherCurrency);

        var overlapping = await cash.GetAlertHistory(owner.Id, history,
        [
            new(weekStart, pln.Id, LabelId: target.Id),
            new(weekStart, pln.Id, AmountComparison: AlertComparisonOperator.Equal, AmountThreshold: 10m)
        ], ct);
        Assert.Equal(expectedIds.Take(20), overlapping.Select(t => t.EntryId));

        async Task Matches(AlertComparisonOperator comparison, params CashEntry[] expected)
        {
            var actual = await cash.GetAlertHistory(owner.Id, history,
                [new(weekStart, usd.Id, AmountComparison: comparison, AmountThreshold: 50m)], ct);
            Assert.Equal(expected.Select(e => e.EntryId).Order(), actual.Select(e => e.EntryId).Order());
        }
    }

    private static CashEntry Entry(int userId, int currencyId, DateTime date, decimal change, string description, params FinancialLabel[] labels) =>
        new(0, date, change) { UserId = userId, CurrencyId = currencyId, Description = description, Labels = labels };
}