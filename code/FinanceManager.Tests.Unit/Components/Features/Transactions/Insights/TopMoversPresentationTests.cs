using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Insights;

[Trait("Category", "Unit")]
public sealed class TopMoversPresentationTests
{
    private static readonly DateTime _day = new(2026, 12, 5, 9, 30, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(TransactionKindDto.Cash, "Rent payment", "Rent", 1000, "PLN", "Rent payment", "5 Dec · Rent", "+1,000.00 PLN")]
    [InlineData(TransactionKindDto.Cash, null, "Groceries", -12.5, "PLN", "Groceries", "5 Dec · Groceries", "-12.50 PLN")]
    [InlineData(TransactionKindDto.Cash, " ", null, -1, "USD", "Transaction", "5 Dec · Uncategorised", "-1.00 USD")]
    [InlineData(TransactionKindDto.Bond, "EDO1235", null, 3, null, "EDO1235", "5 Dec · Uncategorised", "+3 units")]
    [InlineData(TransactionKindDto.Bond, null, "Savings", -1.5, null, "Bond", "5 Dec · Savings", "-1.5 units")]
    [InlineData(TransactionKindDto.Investment, "CSPX", "Buy", -500.01, "USD", "CSPX", "5 Dec · Buy", "-500.01 USD")]
    [InlineData(TransactionKindDto.Investment, null, null, 116.89, "USD", "Trade", "5 Dec · Sell", "+116.89 USD")]
    [InlineData(TransactionKindDto.Dividend, "iShares Core S&P 500", null, 10.5, "USD", "iShares Core S&P 500", "5 Dec · Dividend", "+10.50 USD")]
    public void DescribesEachKind_InItsNativeAmount(TransactionKindDto kind, string? title, string? detail, double amount, string? currency,
        string expectedTitle, string expectedSubtitle, string expectedAmount)
    {
        var mover = new TransactionMoverDto(kind, 1, _day, title, detail, (decimal)amount, currency);

        Assert.Equal(expectedTitle, TopMoversPresentation.Title(mover));
        Assert.Equal(expectedSubtitle, TopMoversPresentation.Subtitle(mover));
        Assert.Equal(expectedAmount, TopMoversPresentation.Amount(mover));
    }

    [Fact]
    public void NamesTheCurrenciesLeftOutOfTheRanking()
    {
        Assert.Null(TopMoversPresentation.UnrankedNote([]));
        Assert.Equal("USD entries not ranked: no exchange rate.", TopMoversPresentation.UnrankedNote(["USD"]));
        Assert.Equal("EUR, USD entries not ranked: no exchange rate.", TopMoversPresentation.UnrankedNote(["EUR", "USD"]));
        Assert.Null(TopMoversPresentation.UnpricedNote(0));
        Assert.Equal("1 trade not ranked: no price.", TopMoversPresentation.UnpricedNote(1));
        Assert.Equal("1,200 trades not ranked: no price.", TopMoversPresentation.UnpricedNote(1200));
    }
}