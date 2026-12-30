using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Services;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Transactions.Bonds.Details;

internal class BondUnrealizedGainLossCalculator(ICurrencyExchangeService currencyExchangeService) : IBondUnrealizedGainLossCalculator
{
    private const string _bondsGroupName = "Bonds";

    public async Task<UnrealizedGainLossInstrumentResult?> CalculateAsync(OwnerLedgerPosition position, BondDetails? details, Currency currency, DateTime asOfDate)
    {
        // A pooled balance above zero is only reachable through purchases, so no separate buy scan is needed.
        if (position.Value <= 0m) return null;

        if (details is null)
            return Excluded(position, $"Bond {position.PartitionId}", asOfDate, "Missing bond details. Excluded from unrealized totals.");

        if (!PooledBondValuation.TryValueWithDetails(position, DateOnly.FromDateTime(asOfDate), details, out var value))
            return Excluded(position, details.Name, asOfDate, "No usable bond rate. Excluded from unrealized totals.") with { IsPriced = false, CurrentValue = null, UnrealizedGainLoss = null, UnrealizedGainLossPercent = null };

        var exchangeRate = details.Currency == currency
            ? 1m
            : await currencyExchangeService.GetExchangeRateAsync(details.Currency, currency, asOfDate) ?? 0m;

        if (exchangeRate <= 0)
            return Excluded(position, details.Name, asOfDate, "Missing FX rate for selected currency. Excluded from unrealized totals.");

        var weightedAverageCostPerUnit = details.UnitValue * exchangeRate;
        var quantity = position.Value;
        var costBasis = quantity * weightedAverageCostPerUnit;

        var currentValue = value * exchangeRate;
        var gainLoss = new GainLoss(costBasis, currentValue);

        return new UnrealizedGainLossInstrumentResult(
            _bondsGroupName,
            position.PartitionId.ToString(),
            details.Name,
            quantity,
            costBasis,
            currentValue,
            gainLoss.Amount,
            gainLoss.Percent,
            asOfDate,
            false,
            null
        );
    }

    private static UnrealizedGainLossInstrumentResult Excluded(OwnerLedgerPosition position, string name, DateTime asOfDate, string warning) =>
        new(_bondsGroupName, position.PartitionId.ToString(), name, position.Value, 0, 0, 0, 0, asOfDate, true, warning);
}