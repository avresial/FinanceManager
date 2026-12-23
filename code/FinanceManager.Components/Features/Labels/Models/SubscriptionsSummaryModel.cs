using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Components.Features.Labels.Models;

/// <summary>
/// Rendered content of the Subscriptions page summary tiles. Derived from the active subscriptions
/// only, so muting or cancelling one changes it while the list below still shows the item.
/// </summary>
/// <param name="LeftOutCurrencies">Currencies of active subscriptions the costs leave out because they have no exchange rate; empty without any.</param>
public sealed record SubscriptionsSummaryModel(int ActiveCount, decimal MonthlyCost, int IncreaseCount, string LeftOutCurrencies = "")
{
    /// <summary>What the tiles render for a user with no active subscriptions.</summary>
    public static SubscriptionsSummaryModel Empty { get; } = new(0, 0m, 0);

    /// <summary>Twelve times the monthly cost, as the "Annual equivalent" tile shows it.</summary>
    public decimal AnnualCost => MonthlyCost * 12m;

    /// <summary>Aggregates the tiles from a full subscription list, ignoring muted and cancelled items.</summary>
    /// <param name="subscriptions">The subscriptions to aggregate.</param>
    /// <param name="currency">Code of the preferred currency; only costs in it are added up.</param>
    public static SubscriptionsSummaryModel FromSubscriptions(IEnumerable<RecurringTransactionResult> subscriptions, string currency)
    {
        var active = subscriptions.Where(x => !x.IsIncome && !x.IsMuted && !x.IsCancelled).ToList();
        return new SubscriptionsSummaryModel(
            active.Count,
            active.Where(x => x.Currency == currency).Sum(x => x.MonthlyCost),
            active.Count(x => x.HasPriceIncrease),
            UnconvertedCurrencies.Describe(active.Select(x => x.Currency), currency));
    }
}