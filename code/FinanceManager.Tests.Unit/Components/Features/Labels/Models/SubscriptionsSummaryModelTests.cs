using FinanceManager.Components.Features.Labels.Models;
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Tests.Unit.Components.Features.Labels.Models;

[Trait("Category", "Unit")]
public class SubscriptionsSummaryModelTests
{
    [Fact]
    public void FromSubscriptions_IgnoresMutedAndCancelled()
    {
        var model = SubscriptionsSummaryModel.FromSubscriptions(
        [
            Subscription("Netflix", 30m),
            Subscription("Spotify", 20m, isMuted: true),
            Subscription("Gym", 100m, isCancelled: true)
        ], "PLN");

        Assert.Equal(1, model.ActiveCount);
        Assert.Equal(30m, model.MonthlyCost);
        Assert.Equal(360m, model.AnnualCost);
    }

    [Fact]
    public void FromSubscriptions_CountsOnlyActivePriceIncreases()
    {
        var model = SubscriptionsSummaryModel.FromSubscriptions(
        [
            Subscription("Netflix", 30m, lastAmount: 35m, previousAmount: 30m),
            Subscription("Spotify", 20m, lastAmount: 20m, previousAmount: 25m),
            Subscription("Gym", 100m, lastAmount: 120m, previousAmount: 100m, isCancelled: true)
        ], "PLN");

        Assert.Equal(1, model.IncreaseCount);
    }

    [Fact]
    public void FromSubscriptions_NoActiveSubscriptions_MatchesEmpty()
    {
        var model = SubscriptionsSummaryModel.FromSubscriptions([Subscription("Netflix", 30m, isMuted: true)], "PLN");

        Assert.Equal(SubscriptionsSummaryModel.Empty, model);
    }

    [Fact]
    public void FromSubscriptions_LeavesOutCostsInAnotherCurrencyAndNamesIt()
    {
        var withoutRate = Subscription("Cloudbox", 10m, lastAmount: 11m, previousAmount: 10m);
        withoutRate.Currency = "USD";

        var model = SubscriptionsSummaryModel.FromSubscriptions([Subscription("Streambox", 30m), withoutRate], "PLN");

        Assert.Equal(new SubscriptionsSummaryModel(2, 30m, 1, "USD"), model);
    }

    [Fact]
    public void FromSubscriptions_CountsIncreasesInTheOriginalCurrency()
    {
        var samePrice = Subscription("Streambox", 40m, lastAmount: 40m, previousAmount: 39m);
        samePrice.Original = new("USD", 10m, 10m);
        var raised = Subscription("Cloudbox", 40m, lastAmount: 40m, previousAmount: 40m);
        raised.Original = new("JPY", 1_000m, 999m);

        Assert.Equal(1, SubscriptionsSummaryModel.FromSubscriptions([samePrice, raised], "PLN").IncreaseCount);
    }

    [Fact]
    public void FromSubscriptions_IgnoresRecurringIncome()
    {
        var income = Subscription("Salary", 5_000m);
        income.IsIncome = true;

        var model = SubscriptionsSummaryModel.FromSubscriptions([Subscription("Netflix", 30m), income], "PLN");

        Assert.Equal(1, model.ActiveCount);
        Assert.Equal(30m, model.MonthlyCost);
    }

    private static RecurringTransactionResult Subscription(
        string name,
        decimal monthlyCost,
        decimal lastAmount = 0m,
        decimal previousAmount = 0m,
        bool isMuted = false,
        bool isCancelled = false) =>
        new(name, monthlyCost)
        {
            MonthlyCost = monthlyCost,
            Currency = "PLN",
            LastAmount = lastAmount,
            PreviousAmount = previousAmount,
            IsMuted = isMuted,
            IsCancelled = isCancelled
        };
}