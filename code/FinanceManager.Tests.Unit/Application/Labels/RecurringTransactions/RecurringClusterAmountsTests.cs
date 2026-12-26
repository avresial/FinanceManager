using FinanceManager.Application.Labels.RecurringTransactions;

namespace FinanceManager.Tests.Unit.Application.Labels.RecurringTransactions;

[Trait("Category", "Unit")]
public class RecurringClusterAmountsTests
{
    [Fact]
    public void Fits_AnswersAsComparingEveryAmountWithTheMedianDoes()
    {
        var random = new Random(1449);
        for (var run = 0; run < 2_000; run++)
        {
            var amounts = new RecurringClusterAmounts();
            var added = new List<decimal>();
            var basis = random.Next(1, 100_000) / 100m;
            for (var i = 0; i < 40; i++)
            {
                // Mostly around the edges of the 5% tolerance.
                var amount = Math.Max(0.01m, Math.Round(basis * random.Next(880, 1_130) / 1_000m, 2));
                List<decimal> prospective = [.. added, amount];
                var median = RecurringAmounts.Median(prospective);
                var expected = prospective.All(x => RecurringAmounts.AreSimilar(median, x));

                Assert.Equal(expected, amounts.Fits(amount));
                if (!expected) continue;
                amounts.Add(amount);
                added.Add(amount);
            }
        }
    }
}