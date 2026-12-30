using FinanceManager.Application.Alerts.Models;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Shared.Services;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Alerts;

[Trait("Category", "Unit")]
public sealed class AlertLimitServiceTests
{
    private static readonly DateTime _today = new(2026, 12, 30);

    [Fact]
    public async Task PassedThenClosest_IncludingLowerBoundsAndUnavailableAmounts()
    {
        var rows = await Convert(
            Row("No price change", 0, type: AlertType.SubscriptionPriceChange),
            Row("No big purchase", 0, type: AlertType.LargeTransaction),
            Row("Balance", 105) with { ComparisonOperator = AlertComparisonOperator.LessThan },
            Row("Unknown", 93, "Currency #808"),
            Row("No rate", 87, "XYZ"),
            Row("Turned off", 97) with { Status = AlertTriggerStatus.Disabled },
            Row("Purchase", 105, "USD", AlertType.LargeTransaction, true),
            Row("Change", 5, "USD", AlertType.SubscriptionPriceChange, true) with { Threshold = 0 },
            Row("Zero spending", 0));

        Assert.Equal(["Change", "Purchase", "Balance", "Unknown", "No rate", "Zero spending", "No big purchase", "No price change"],
            rows.Select(x => x.Title));
        Assert.Equal(420m, rows[1].Value);
        Assert.Equal(400m, rows[1].Threshold);
        Assert.Equal(.95m, rows[2].Progress);
        Assert.Equal(105m, rows[2].Value);
        Assert.Null(rows[3].Value);
        Assert.Null(rows[4].Threshold);
        Assert.Equal(.87m, rows[4].Progress);
        Assert.Equal(0m, rows[5].Progress);
        Assert.All(rows.Skip(6), x => Assert.Null(x.Progress));
    }

    private static async Task<IReadOnlyList<AlertLimit>> Convert(params AlertEvaluationOutcome[] outcomes)
    {
        var ct = TestContext.Current.CancellationToken;
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(x => x.GetCurrency(0, ct)).ReturnsAsync(DefaultCurrency.PLN);
        var exchange = new Mock<ICurrencyExchangeService>();
        exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), DefaultCurrency.PLN, _today.AddDays(-7), _today,
            It.IsAny<ExchangeRateLookupLimit>(), ct)).ReturnsAsync([]);
        exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "USD"), DefaultCurrency.PLN,
            _today.AddDays(-7), _today, It.IsAny<ExchangeRateLookupLimit>(), ct)).ReturnsAsync([(_today.AddDays(-1), 4m)]);
        var service = new AlertLimitService(currencies.Object, exchange.Object, Mock.Of<IExchangeRateRepository>(),
            Mock.Of<IDateTimeProvider>(x => x.UtcNow == _today));
        return await service.ConvertAsync(outcomes, 0, ct);
    }

    private static AlertEvaluationOutcome Row(string title, decimal amount, string code = "PLN",
        AlertType type = AlertType.CategorySpending, bool passed = false) =>
        new(Guid.NewGuid(), title, type, passed ? AlertTriggerStatus.Triggered : AlertTriggerStatus.Healthy,
            passed, null, false, DeDuplicationReason.None, amount, 100, AlertComparisonOperator.GreaterThan,
            "", "", _today, new Dictionary<string, string> { ["CurrencyCode"] = code });
}