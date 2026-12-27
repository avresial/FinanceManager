using FinanceManager.Application.Shared.Options;
using FinanceManager.Infrastructure.Features.Assets.Providers;
using Microsoft.Extensions.Options;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Assets.Providers;

[Trait("Category", "Unit")]
public class AlphaVantageRequestBudgetTests
{
    [Fact]
    public void TryConsume_StopsAtFreeTierDailyLimit()
    {
        var budget = new AlphaVantageRequestBudget(Options.Create(new StockApiOptions()));
        Assert.All(Enumerable.Range(0, 25), _ => Assert.True(budget.TryConsume()));
        Assert.False(budget.TryConsume());
        Assert.True(budget.TryConsume(DateTimeOffset.UtcNow.AddDays(1)));
    }

    [Fact]
    public void TryConsume_UsesConfiguredDailyLimit()
    {
        var budget = new AlphaVantageRequestBudget(Options.Create(new StockApiOptions { DailyRequestLimit = 3 }));

        Assert.All(Enumerable.Range(0, 3), _ => Assert.True(budget.TryConsume()));
        Assert.False(budget.TryConsume());
    }
}