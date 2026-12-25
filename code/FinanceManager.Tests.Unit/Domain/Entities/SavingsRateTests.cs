using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Tests.Unit.Domain.Entities;

[Trait("Category", "Unit")]
public class SavingsRateTests
{
    [Fact]
    public void GetPercentage_UsesSavedAmountAndAllowsNegativeRates()
    {
        var rate = new SavingsRate { Salary = 10_000m, Spending = 12_000m };

        Assert.Equal(-2_000m, rate.Saved);
        Assert.Equal(-0.2m, rate.GetPercentage());
    }

    [Fact]
    public void GetPercentage_WithoutSalaryIsUndefined()
    {
        var rate = new SavingsRate { Spending = 100m };

        Assert.False(rate.HasRate);
        Assert.Null(rate.GetPercentage());
    }

    [Fact]
    public void GetPercentage_WithNetNegativeSalaryIsUndefined()
    {
        var rate = new SavingsRate { Salary = -100m, Spending = 100m };

        Assert.Null(rate.GetPercentage());
    }

    [Fact]
    public void Left_IsSalaryMinusSpendingAndInvestedAndMayBeNegative()
    {
        Assert.Equal(50m, new SavingsRate { Salary = 1000m, Spending = 700m, Invested = 250m }.Left);
        Assert.Equal(-50m, new SavingsRate { Salary = 1000m, Spending = 700m, Invested = 350m }.Left);
    }
}