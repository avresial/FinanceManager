using FinanceManager.Components.Features.Transactions.Cash.Models;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Currencies.Entities;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Investments.Services;

/// <summary>
/// What a sale should leave in the cash ledger. The investment ledger does not move cash by itself, so after a sale the
/// Assets value drops by the sold amount until the user records the matching inflow.
/// </summary>
public static class InvestmentSaleProceeds
{
    /// <summary>
    /// The cash entry for a sale: quantity × unit price − fee, in the trade's currency and on its date. A trade quoted in a
    /// minor unit (pence, GBX) is booked in its major currency (GBP), at 1/100. Null for a buy, or for a sale whose fee
    /// eats all of it, where there is no inflow to record.
    /// </summary>
    public static CashEntryPrefill? ForSale(InvestmentTransactionDto trade)
    {
        if (trade.Type != InvestmentTransactionTypeDto.Sell) return null;

        var net = trade.Quantity * trade.UnitPrice - (trade.Fee ?? 0m);
        var currency = trade.Currency;
        // Every minor quote unit in MinorQuoteUnits is a hundredth of its major currency.
        if (DefaultCurrency.MinorQuoteUnits.TryGetValue(currency, out var majorCurrency))
        {
            net /= 100m;
            currency = majorCurrency;
        }

        var proceeds = Math.Round(net, 2, MidpointRounding.AwayFromZero);
        if (proceeds <= 0m) return null;

        var instrument = string.IsNullOrWhiteSpace(trade.Ticker) ? "investment" : trade.Ticker;
        var quantity = trade.Quantity.ToString("0.########", CultureInfo.InvariantCulture);
        return new CashEntryPrefill(proceeds, currency, trade.TradeDate, $"Sale of {quantity} {instrument}");
    }
}