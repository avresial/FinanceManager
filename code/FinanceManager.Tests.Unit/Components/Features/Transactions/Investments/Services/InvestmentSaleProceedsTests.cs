using FinanceManager.Components.Features.Transactions.Cash.Models;
using FinanceManager.Components.Features.Transactions.Investments.Services;
using FinanceManager.Contracts.Transactions.Investments;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Investments.Services;

[Trait("Category", "Unit")]
public class InvestmentSaleProceedsTests
{
    private static InvestmentTransactionDto Trade(
        InvestmentTransactionTypeDto type = InvestmentTransactionTypeDto.Sell, decimal quantity = 10m, decimal unitPrice = 25.5m,
        decimal? fee = null, string currency = "USD", string ticker = "AAPL") =>
        new(1, 1, 7, type, quantity, unitPrice, currency, new DateOnly(2026, 11, 20), fee, null, ticker);

    [Fact]
    public void Sale_IsQuantityTimesPriceMinusFee_InTheTradeCurrencyOnTheTradeDate()
    {
        var prefill = InvestmentSaleProceeds.ForSale(Trade(fee: 4.99m));

        Assert.Equal(new CashEntryPrefill(250.01m, "USD", new DateOnly(2026, 11, 20), "Sale of 10 AAPL"), prefill);
    }

    [Fact]
    public void Sale_WithoutAFee_IsTheGrossAmount() =>
        Assert.Equal(255m, InvestmentSaleProceeds.ForSale(Trade())!.Amount);

    [Fact]
    public void Sale_RoundsToTwoDecimals_AwayFromZero() =>
        Assert.Equal(1.01m, InvestmentSaleProceeds.ForSale(Trade(quantity: 0.3333m, unitPrice: 3.03m))!.Amount);

    [Fact]
    public void Sale_NamesAFractionalQuantityWithoutTrailingZeros() =>
        Assert.Equal("Sale of 0.5 BTC", InvestmentSaleProceeds.ForSale(Trade(quantity: 0.5m, unitPrice: 100m, ticker: "BTC"))!.Description);

    [Fact]
    public void SaleQuotedInPence_IsBookedInPounds() =>
        Assert.Equal(new CashEntryPrefill(878.50m, "GBP", new DateOnly(2026, 11, 20), "Sale of 10 VUSA"),
            InvestmentSaleProceeds.ForSale(Trade(quantity: 10m, unitPrice: 8785m, currency: "GBX", ticker: "VUSA")));

    [Theory]
    [InlineData("GBX", "GBP")]
    [InlineData("GBP.", "GBP")]
    [InlineData("ZAC", "ZAR")]
    [InlineData("ILA", "ILS")]
    public void EveryMinorQuoteUnit_IsBookedInItsMajorCurrencyAtOneHundredth(string quoted, string major)
    {
        var prefill = InvestmentSaleProceeds.ForSale(Trade(quantity: 2m, unitPrice: 5000m, fee: 150m, currency: quoted))!;

        Assert.Equal((98.50m, major), (prefill.Amount, prefill.CurrencyCode));
    }

    [Fact]
    public void SaleQuotedInPence_WhoseFeeEatsEverything_HasNoProceeds() =>
        Assert.Null(InvestmentSaleProceeds.ForSale(Trade(quantity: 1m, unitPrice: 100m, fee: 100m, currency: "GBX")));

    [Fact]
    public void Buy_HasNoProceeds() =>
        Assert.Null(InvestmentSaleProceeds.ForSale(Trade(InvestmentTransactionTypeDto.Buy)));

    [Theory]
    [InlineData(10, 0, 0)]
    [InlineData(1, 10, 10)]
    [InlineData(1, 10, 15)]
    public void Sale_WhoseFeeEatsEverything_HasNoProceeds(double quantity, double unitPrice, double fee) =>
        Assert.Null(InvestmentSaleProceeds.ForSale(Trade(quantity: (decimal)quantity, unitPrice: (decimal)unitPrice, fee: (decimal)fee)));
}