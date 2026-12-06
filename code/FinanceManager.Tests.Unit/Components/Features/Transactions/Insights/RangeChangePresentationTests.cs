using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;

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

    [Theory]
    [InlineData(1, "1 trade is missing a price — its value is excluded from this total.")]
    [InlineData(3, "3 trades are missing a price — their values are excluded from this total.")]
    public void ExplainsUnpricedTrades(int unpricedCount, string text) =>
        Assert.Equal(text, RangeChangePresentation.UnpricedTooltip(unpricedCount));

    [Fact]
    public void Scope_KeepsWholeDays_AndIgnoresFilterOrderCasePaddingAndPaging()
    {
        var start = new DateTime(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
        var morning = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc),
            PageSize: 25, Cursor: null, Kinds: [TransactionKind.Investment, TransactionKind.Cash], Currencies: ["usd", "PLN"], Search: " rent ")
        { IncludeRunningTotals = true });
        var evening = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, new DateTime(2026, 12, 6, 21, 0, 0, DateTimeKind.Utc),
            PageSize: 50, Cursor: new(start.AddDays(5), TransactionKind.Cash, 9), Kinds: [TransactionKind.Cash, TransactionKind.Investment], Currencies: ["PLN", "USD"], Search: "rent"));

        Assert.Equal(morning, evening);
        Assert.NotEqual(morning, RangeChangeModel.ScopeOf(new TransactionLogQuery(start, start.AddMonths(3), Search: "rent")));
        Assert.NotEqual(morning, RangeChangeModel.ScopeOf(new TransactionLogQuery(start, start.AddMonths(3),
            Kinds: [TransactionKind.Cash, TransactionKind.Investment], Currencies: ["PLN", "USD"])));
        // Empty filter collections normalize the same as null.
        Assert.Equal(
            RangeChangeModel.ScopeOf(new TransactionLogQuery(start, start.AddMonths(3))),
            RangeChangeModel.ScopeOf(new TransactionLogQuery(start, start.AddMonths(3), Kinds: [], Currencies: [], Search: "  ", Labels: [" ", ""])));
    }

    [Fact]
    public void Scope_NormalizesLabels_AndDiffersWhenSelectionChanges()
    {
        var start = new DateTime(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);

        var none = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end));
        var first = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end, Labels: [" rent ", "Groceries", "GROCERIES"]));
        var reordered = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end, Labels: ["groceries", "Rent"]));
        var single = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end, Labels: ["Groceries"]));

        Assert.Equal(first, reordered);
        Assert.NotEqual(none, first);
        Assert.NotEqual(first, single);
        Assert.NotEqual(
            RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end, Labels: ["a,b"])),
            RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end, Labels: ["a", "b"])));
    }

    [Fact]
    public void Scope_DiffersByDirection()
    {
        var start = new DateTime(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);

        var all = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end));
        var incoming = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end, Direction: TransactionFlow.In));
        var outgoing = RangeChangeModel.ScopeOf(new TransactionLogQuery(start, end, Direction: TransactionFlow.Out));

        Assert.NotEqual(all, incoming);
        Assert.NotEqual(all, outgoing);
        Assert.NotEqual(incoming, outgoing);
    }
}