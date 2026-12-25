using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;

namespace FinanceManager.Application.MoneyFlow.SavingsRate;

public class SavingsRateService(
    ICashTransactionReader cashTransactionReader,
    IFinancialLabelsRepository financialLabelsRepository,
    ICurrencyRepository currencyRepository,
    ICurrencyExchangeService currencyExchangeService) : ISavingsRateService
{
    public async IAsyncEnumerable<Domain.MoneyFlow.Entities.SavingsRate> GetSavingsRate(int userId, Currency currency, DateTime start, DateTime end)
    {
        var labels = await financialLabelsRepository.GetLabels().ToListAsync();
        // None in a database without the label; several in an older one with duplicates.
        var salaryLabelIds = labels.Where(x => WellKnownFinancialLabels.IsSalary(x.Name)).Select(x => x.Id).ToList();
        var currencies = await currencyRepository.GetCurrencies().ToDictionaryAsync(x => x.Id);
        decimal salary = 0;
        decimal spending = 0;
        decimal invested = 0;
        var labelsById = labels.ToDictionary(label => label.Id);

        foreach (var entry in await cashTransactionReader.GetLabeledEntries(userId, start, end, endInclusive: true))
        {
            var entryLabels = entry.LabelIds.Select(id => labelsById.GetValueOrDefault(id)).OfType<FinancialLabel>().ToList();
            var isSalary = salaryLabelIds.Any(id => entry.LabelIds.Contains(id));
            var isOutflow = entry.ValueChange < 0;
            var isInvestment = isOutflow && FinancialLabelClassificationCatalog.ResolveClassification(entryLabels) == FinancialLabelClassificationCatalog.InvestmentValue;
            if (!isSalary && !isOutflow) continue;

            var entryCurrency = currencies[entry.CurrencyId];
            var amount = entry.ValueChange;
            if (!string.Equals(entryCurrency.ShortName, currency.ShortName, StringComparison.OrdinalIgnoreCase))
            {
                var exchangeRate = await currencyExchangeService.GetExchangeRateAsync(entryCurrency, currency, entry.PostingDate);
                var rate = exchangeRate ?? throw new InvalidOperationException($"No exchange rate from {entryCurrency.ShortName} to {currency.ShortName} on {entry.PostingDate:d}.");
                amount *= rate;
            }

            if (isSalary) salary += amount;
            if (isInvestment) invested += Math.Abs(amount);
            else if (isOutflow) spending += Math.Abs(amount);
        }

        if (salary == 0 && spending == 0 && invested == 0) yield break;

        yield return new Domain.MoneyFlow.Entities.SavingsRate { Start = start, End = end, Salary = salary, Spending = spending, Invested = invested };
    }
}