using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Domain.Dashboard.Dtos;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Insights;

[Trait("Category", "Unit")]
public class RangeChangePresentationTests
{
    [Theory]
    [InlineData(TransactionKind.Cash, "PLN", 1250.5, "Cash · PLN", "+1,250.50 PLN")]
    [InlineData(TransactionKind.Cash, "USD", -85, "Cash · USD", "-85.00 USD")]
    [InlineData(TransactionKind.Cash, null, 0, "Cash", "0.00")]
    [InlineData(TransactionKind.Bond, null, 9, "Bonds", "+9 units")]
    [InlineData(TransactionKind.Bond, null, -2.5, "Bonds", "-2.5 units")]
    [InlineData(TransactionKind.Bond, null, 1234, "Bonds", "+1234 units")]
    [InlineData(TransactionKind.Investment, "USD", -1383.125, "Trades · USD", "-1,383.13 USD")]
    [InlineData(TransactionKind.Dividend, "EUR", 12.345678, "Dividends · EUR", "+12.35 EUR")]
    public void LabelsAndSignsEachLineInItsOwnUnit(TransactionKind kind, string? currency, double net, string label, string amount)
    {
        var line = new RangeChangeLine(kind, currency, (decimal)net, 1);

        Assert.Equal(label, RangeChangePresentation.Label(line));
        Assert.Equal(amount, RangeChangePresentation.FormatNet(line));
    }

    [Theory]
    [InlineData("3M", "Range change · 3M")]
    [InlineData("Custom", "Range change")]
    [InlineData("", "Range change")]
    public void TitleNamesThePreset_ButNotACustomRange(string rangeLabel, string title) =>
        Assert.Equal(title, RangeChangePresentation.Title(rangeLabel));

    [Theory]
    [InlineData(1, "1 transaction")]
    [InlineData(0, "0 transactions")]
    [InlineData(1200, "1,200 transactions")]
    public void CountsTransactions(int count, string text) => Assert.Equal(text, RangeChangePresentation.CountText(count));

    [Fact]
    public void Scope_KeepsWholeDays_AndIgnoresFilterOrderCaseAndPadding()
    {
        var start = new DateTime(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
        var morning = RangeChangeModel.ScopeOf(start, new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc),
            new TransactionLogFilter([TransactionKind.Investment, TransactionKind.Cash], ["usd", "PLN"]), " rent ");
        var evening = RangeChangeModel.ScopeOf(start, new DateTime(2026, 12, 6, 21, 0, 0, DateTimeKind.Utc),
            new TransactionLogFilter([TransactionKind.Cash, TransactionKind.Investment], ["PLN", "USD"]), "rent");

        Assert.Equal(morning, evening);
        Assert.NotEqual(morning, RangeChangeModel.ScopeOf(start, start.AddMonths(3), TransactionLogFilter.None, "rent"));
        Assert.NotEqual(morning, RangeChangeModel.ScopeOf(start, start.AddMonths(3),
            new TransactionLogFilter([TransactionKind.Cash, TransactionKind.Investment], ["PLN", "USD"]), null));
    }
}