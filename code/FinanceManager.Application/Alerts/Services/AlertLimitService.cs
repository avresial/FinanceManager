using FinanceManager.Application.Alerts.Models;
using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Shared.Services;

namespace FinanceManager.Application.Alerts.Services;

public sealed class AlertLimitService(ICurrencyRepository currencies, ICurrencyExchangeService exchange,
    IExchangeRateRepository storedRates, IDateTimeProvider clock)
{
    public async Task<IReadOnlyList<AlertLimit>> ConvertAsync(IReadOnlyList<AlertEvaluationOutcome> outcomes,
        int currencyId, CancellationToken cancellationToken)
    {
        var active = outcomes.Where(x => x.Status != AlertTriggerStatus.Disabled).ToList();
        if (active.Count == 0) return [];

        var target = await currencies.GetCurrency(currencyId, cancellationToken)
            ?? throw new InvalidOperationException("Unknown display currency.");
        var today = clock.UtcNow.Date;
        var codes = active.Select(Code).Where(code => !code.StartsWith("Currency #", StringComparison.Ordinal));
        var rates = await RecurringAmountConverter.GetLatestRatesAsync(codes, target, today.AddDays(-7), today,
            exchange, storedRates, cancellationToken);

        return active.Select(row =>
        {
            decimal? rate = rates.TryGetValue(Code(row), out var value) && value > 0 ? value : null;
            var measured = row.IsTriggered || row.AlertType is not (AlertType.LargeTransaction or AlertType.SubscriptionPriceChange);
            return new AlertLimit(row.AlertId, row.AlertTitle, row.IsTriggered, row.ComparisonOperator,
                measured ? Progress(row) : null, measured ? row.CurrentValue * rate : null, row.Threshold * rate);
        }).OrderByDescending(x => x.Passed).ThenByDescending(x => x.Progress).ThenBy(x => x.Title).ToList();
    }

    private static string Code(AlertEvaluationOutcome row) => row.Context.GetValueOrDefault("CurrencyCode") ?? string.Empty;

    // A lower bound is approached from above. Equality and negative thresholds use the same relative distance.
    private static decimal Progress(AlertEvaluationOutcome row)
    {
        var distance = Math.Abs(row.CurrentValue - row.Threshold);
        if (row.Threshold != 0) distance /= Math.Abs(row.Threshold);
        else if (distance != 0) distance = 1;
        return row.IsTriggered ? 1 + distance : 1 - distance;
    }
}