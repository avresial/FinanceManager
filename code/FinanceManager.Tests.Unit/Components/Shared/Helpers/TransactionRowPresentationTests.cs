using FinanceManager.Components.Shared.Helpers;
using MudBlazor;

namespace FinanceManager.Tests.Unit.Components.Shared.Helpers;

[Trait("Category", "Unit")]
public class TransactionRowPresentationTests
{
    [Theory]
    [InlineData("Salary", Icons.Material.Outlined.Payments)]
    [InlineData("GROCERIES", Icons.Material.Outlined.ShoppingCart)]
    [InlineData("Dining Out", Icons.Material.Outlined.Restaurant)]
    [InlineData("Transportation", Icons.Material.Outlined.Train)]
    [InlineData("Loan repayment", Icons.Material.Outlined.AccountBalance)]
    [InlineData("Car-insurance", Icons.Material.Outlined.DirectionsCar)]
    [InlineData("Rental fees", Icons.Material.Outlined.Home)]
    public void IconFor_MatchesKeywordsAtTheStartOfAWord(string label, string expected) =>
        Assert.Equal(expected, TransactionRowPresentation.IconFor(label));

    [Theory]
    [InlineData(null)]
    [InlineData("Something unusual")]
    [InlineData("Current account")]
    public void IconFor_FallsBackToANeutralReceipt(string? label) =>
        Assert.Equal(Icons.Material.Outlined.ReceiptLong, TransactionRowPresentation.IconFor(label));
}