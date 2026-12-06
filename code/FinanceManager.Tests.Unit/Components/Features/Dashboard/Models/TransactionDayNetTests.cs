using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using System.Globalization;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Models;

[Trait("Category", "Unit")]
public class TransactionDayNetTests
{
    private static readonly DateTime _day = new(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Calculate_KeepsOnePartPerCurrency_ThenBondUnits()
    {
        var net = TransactionDayNet.Calculate(
        [
            Cash(1, -300m, "PLN"),
            Trade(2, InvestmentTransactionTypeDto.Sell, 0.25m, 428.72m, "USD"),
            Bond(3, 3m),
            Cash(4, -46m, "PLN"),
        ]);

        Assert.Equal(["-346.00 PLN", "+107.18 USD", "+3 units"], net.Select(part => part.Text));
        Assert.Equal(["PLN", "USD", null], net.Select(part => part.Currency));
    }

    [Fact]
    public void Calculate_AddsTradeCashImpactsToCashInTheSameCurrency()
    {
        var net = TransactionDayNet.Calculate([Cash(1, 1_000m, "PLN"), Trade(2, InvestmentTransactionTypeDto.Buy, 2m, 100m, "PLN", fee: 5m)]);

        var part = Assert.Single(net);
        Assert.Equal(795m, part.Amount);
        Assert.Equal("+795.00 PLN", part.Text);
    }

    [Fact]
    public void Calculate_SubtractsFeesFromBuysAndSells()
    {
        var net = TransactionDayNet.Calculate(
        [
            Trade(1, InvestmentTransactionTypeDto.Buy, 2m, 100m, "USD", fee: 5m),
            Trade(2, InvestmentTransactionTypeDto.Sell, 3m, 50m, "USD", fee: 1.5m),
        ]);

        // Buy: -(200 + 5); sell: 150 - 1.5.
        Assert.Equal("-56.50 USD", Assert.Single(net).Text);
    }

    [Fact]
    public void Calculate_AddsDividendsReceivedInTheirPayoutCurrency()
    {
        var net = TransactionDayNet.Calculate(
        [
            Cash(1, -10m, "USD"),
            new DividendTransactionHistoryItem(new DividendPaymentDto(2, 8, "Fund", "FUND", DateOnly.FromDateTime(_day), 12.34m, "USD", null)),
            new DividendTransactionHistoryItem(new DividendPaymentDto(3, 8, "Fund", "FUND", DateOnly.FromDateTime(_day), 5m, "EUR", null)),
        ]);

        Assert.Equal(["+2.34 USD", "+5.00 EUR"], net.Select(part => part.Text));
    }

    [Fact]
    public void Calculate_SumsBondUnitsAcrossBonds()
    {
        var net = TransactionDayNet.Calculate([Bond(1, 5m, bondDetailsId: 1), Bond(2, -2.5m, bondDetailsId: 2)]);

        var part = Assert.Single(net);
        Assert.True(part.IsUnits);
        Assert.Equal("+2.5 units", part.Text);
    }

    [Fact]
    public void UnitsText_IgnoresTheCurrentCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
            Assert.Equal("+2.5 units", new DayNetPart(2.5m, null).Text);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Calculate_KeepsAZeroNet_WithoutASign()
    {
        var net = TransactionDayNet.Calculate([Cash(1, 250m, "EUR"), Cash(2, -250m, "EUR"), Bond(3, 2m), Bond(4, -2m)]);

        Assert.Equal(["0.00 EUR", "0 units"], net.Select(part => part.Text));
        Assert.All(net, part => Assert.Equal(0m, part.DisplayedAmount));
    }

    [Fact]
    public void DisplayedAmount_RoundsLikeTheText_SoATinyRemainderIsNeutral()
    {
        var part = new DayNetPart(-0.001m, "USD");

        Assert.Equal(0m, part.DisplayedAmount);
        Assert.Equal("0.00 USD", part.Text);
    }

    [Fact]
    public void Calculate_ReturnsNoParts_ForAnEmptyDay()
    {
        Assert.Empty(TransactionDayNet.Calculate([]));
    }

    private static CurrencyTransactionHistoryItem Cash(long id, decimal valueChange, string currency) =>
        new(currency, new CashEntry(id, _day, valueChange));

    private static BondTransactionHistoryItem Bond(long id, decimal units, int bondDetailsId = 1) =>
        new(new BondEntry(id, _day, units, bondDetailsId));

    private static InvestmentTransactionHistoryItem Trade(long id, InvestmentTransactionTypeDto type, decimal quantity, decimal unitPrice, string currency, decimal? fee = null) =>
        new(new InvestmentTransactionDto(id, 7, 1, type, quantity, unitPrice, currency, DateOnly.FromDateTime(_day), fee, null));
}