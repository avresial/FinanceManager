namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>What one investment earned, or all of them together, and why. Amounts are whole cents.</summary>
/// <param name="Key">Identifies the investment across refreshes.</param>
public sealed record InvestmentEarningsRowModel(
    string Key, string Name, decimal PricesAndInterest, decimal ExchangeRates, decimal TradingFees, decimal PaidIn)
{
    public decimal Earned => PricesAndInterest + ExchangeRates + TradingFees;
}