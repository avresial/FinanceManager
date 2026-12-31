using FinanceManager.Application.TransactionRules;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.TransactionRules;
using FinanceManager.Domain.TransactionRules.Actions;
using FinanceManager.Domain.TransactionRules.Conditions;
using FinanceManager.Domain.Transactions.Cash.Entities;
using Moq;

namespace FinanceManager.Tests.Unit.Application.TransactionRules;

[Trait("Category", "Unit")]
public class TransactionRuleApplicationTests
{
    [Fact]
    public void ApplyTo_BuildsLabelLookupOncePerApplicationOnlyWhenRulesChangeAnEntry()
    {
        var rules = new[]
        {
            new TransactionRule(Guid.NewGuid(), "Label grocery trips", 1,
                [new ContractorCondition("Shop")], [new SetLabelsAction(["food", "Missing"])])
        };
        IReadOnlyCollection<FinancialLabel> labels =
        [
            new() { Id = 9, Name = "Food" },
            new() { Id = 4, Name = " FOOD " }
        ];
        var catalog = new Mock<IReadOnlyCollection<FinancialLabel>>();
        catalog.Setup(value => value.GetEnumerator()).Returns(labels.GetEnumerator);
        var application = new TransactionRuleApplication(rules, catalog.Object);

        Assert.False(application.ApplyTo(Entry("Station")));
        catalog.Verify(value => value.GetEnumerator(), Times.Never);

        var first = Entry("Shop");
        var second = Entry("Shop");
        Assert.True(application.ApplyTo(first));
        Assert.True(application.ApplyTo(second));
        Assert.Equal(4, Assert.Single(first.Labels).Id);
        Assert.Equal(4, Assert.Single(second.Labels).Id);
        catalog.Verify(value => value.GetEnumerator(), Times.Once);

        var separateApplication = new TransactionRuleApplication(rules, [new() { Id = 11, Name = "Food" }]);
        var third = Entry("Shop");
        Assert.True(separateApplication.ApplyTo(third));
        Assert.Equal(11, Assert.Single(third.Labels).Id);
    }

    private static CashEntry Entry(string contractor) => new(1, DateTime.UnixEpoch, -20m)
    {
        ContractorDetails = contractor,
        Description = "Purchase"
    };
}