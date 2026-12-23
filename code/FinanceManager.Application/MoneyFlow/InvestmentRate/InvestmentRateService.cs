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
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.MoneyFlow.InvestmentRate;

public class InvestmentRateService(
    ICashTransactionReader cashTransactionReader,
    IFinancialLabelsRepository financialLabelsRepository,
    IInvestmentTransactionRepository investmentTransactionRepository,
    ICurrencyRepository currencyRepository,
    ICurrencyExchangeService currencyExchangeService) : IInvestmentRateService
{
    public async IAsyncEnumerable<Domain.MoneyFlow.Entities.InvestmentRate> GetInvestmentRate(int userId, Currency currency, DateTime start, DateTime end)
    {
        var labels = await financialLabelsRepository.GetLabels().ToListAsync();
        // None in a database without the label; several in an older one with duplicates.
        var salaryLabelIds = labels.Where(x => WellKnownFinancialLabels.IsSalary(x.Name)).Select(x => x.Id).ToList();

        // Only salary that actually landed inside the window counts. Borrowing an earlier month's
        // salary would report a rate against income the user has not received yet.
        decimal salary = 0;
        foreach (var labelId in salaryLabelIds)
        {
            var entries = await cashTransactionReader.GetLabeledEntries(userId, start, end, endInclusive: true, labelId: labelId);
            // An entry with several salary labels counts once, under the first of them.
            salary += entries.Where(entry => salaryLabelIds.First(id => entry.LabelIds.Contains(id)) == labelId).Sum(entry => entry.ValueChange);
        }

        decimal investmentsChange = 0;
        var transactions = await investmentTransactionRepository.GetByUser(userId, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end));
        foreach (var transaction in transactions)
        {
            var amount = transaction.Type == Domain.Transactions.Investments.Entities.InvestmentTransactionType.Buy
                ? transaction.Quantity * transaction.UnitPrice + (transaction.Fee ?? 0m)
                : -transaction.Quantity * transaction.UnitPrice + (transaction.Fee ?? 0m);

            if (!string.Equals(transaction.Currency, currency.ShortName, StringComparison.OrdinalIgnoreCase))
            {
                var sourceCurrency = await currencyRepository.GetOrAdd(transaction.Currency, transaction.Currency);
                var exchangeRate = await currencyExchangeService.GetExchangeRateAsync(
                    sourceCurrency, currency, transaction.TradeDate.ToDateTime(TimeOnly.MinValue));
                amount *= exchangeRate ?? throw new InvalidOperationException($"No exchange rate from {sourceCurrency.ShortName} to {currency.ShortName} on {transaction.TradeDate}.");
            }

            investmentsChange += amount;
        }

        if (salary == 0 && investmentsChange == 0) yield break;

        yield return new()
        {
            Start = start,
            End = end,
            Salary = salary,
            InvestmentsChange = investmentsChange
        };
    }
}