using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.MoneyFlow.Balances;

/// <summary>Native amounts to convert at the valuation date, shared by net worth and closing balance.</summary>
internal static class HeldBalanceAmounts
{
    // Resolves each distinct currency id once; unknown ids are reported in a single warning and left out of the flows.
    public static async Task<Dictionary<int, Currency>> ResolveCurrenciesAsync(
        IEnumerable<int> currencyIds, ICurrencyRepository currencyRepository, ILogger logger, CancellationToken cancellationToken = default)
    {
        Dictionary<int, Currency> currencies = [];
        List<int> unknownCurrencyIds = [];
        foreach (var currencyId in currencyIds.Distinct())
        {
            if (await currencyRepository.GetCurrency(currencyId, cancellationToken) is Currency entryCurrency)
                currencies[currencyId] = entryCurrency;
            else
                unknownCurrencyIds.Add(currencyId);
        }

        if (unknownCurrencyIds.Count > 0)
            logger.LogWarning("Money flow left out the cash entries of unknown currency id(s) {CurrencyIds}.", unknownCurrencyIds);

        return currencies;
    }

    public static void AddCash(List<MoneyFlowAmount> amounts, DateTime date, IEnumerable<OwnerLedgerPosition> positions,
        IReadOnlyDictionary<int, Currency> currencies)
    {
        foreach (var position in positions)
            if (position.Value != 0m && currencies.TryGetValue(position.PartitionId, out var currency))
                amounts.Add(new MoneyFlowAmount(date.Date, position.Value, currency));
    }

    public static IReadOnlyList<string> AddBonds(List<MoneyFlowAmount> amounts, DateTime date, IEnumerable<OwnerLedgerPosition> positions,
        BondDashboardContext context, PooledBondValuation valuation) =>
        AddBonds(amounts, date, positions, context, valuation, principals: []);

    /// <summary>Also adds the principal of every bond it could value, and returns the names of those it could not.</summary>
    public static IReadOnlyList<string> AddBonds(List<MoneyFlowAmount> amounts, DateTime date, IEnumerable<OwnerLedgerPosition> positions,
        BondDashboardContext context, PooledBondValuation valuation, List<MoneyFlowAmount> principals)
    {
        List<string> missingBonds = [];
        var day = DateOnly.FromDateTime(date);
        foreach (var position in positions)
        {
            if (position.Value == 0m) continue;
            var details = context.GetDetails(position.PartitionId);
            if (!valuation.TryValueOn(position, day, out var value))
                missingBonds.Add(details.Name);
            else
            {
                principals.Add(new MoneyFlowAmount(date.Date, position.Value * details.UnitValue, details.Currency));
                if (value != 0m)
                    amounts.Add(new MoneyFlowAmount(date.Date, value, details.Currency));
            }
        }

        return missingBonds;
    }
}