using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.MoneyFlow.InvestmentPaycheck;

public class InvestmentPaycheckEstimatorService(
    ICashTransactionReader cashTransactionReader,
    IFinancialLabelsRepository financialLabelsRepository,
    IInvestmentValuationService investmentValuationService,
    IBondTransactionReader bondTransactionReader,
    BondDashboardContext bondDashboardContext,
    ICurrencyRepository currencyRepository,
    MoneyFlowRateCache rateCache,
    ILogger<InvestmentPaycheckEstimatorService> logger) : IInvestmentPaycheckEstimatorService
{
    public async Task<InvestmentPaycheckEstimate> GetEstimate(int userId, Currency currency, DateTime asOfDate, decimal annualWithdrawalRate = 0.05m, int salaryMonths = 3)
    {
        if (asOfDate > DateTime.UtcNow)
            asOfDate = DateTime.UtcNow;

        if (annualWithdrawalRate <= 0)
            annualWithdrawalRate = 0.05m;

        // Bound the daily FX series even for direct API callers.
        salaryMonths = salaryMonths <= 0 ? 3 : Math.Min(salaryMonths, 120);
        var month = new DateTime(asOfDate.Year, asOfDate.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var start = month.AddMonths(-Math.Min(salaryMonths, (month.Year - 1) * 12 + month.Month - 1));
        var day = asOfDate.Date;
        HashSet<string> skipped = [];
        List<MoneyFlowAmount> amounts = [];
        var missingBonds = await AddBonds(userId, asOfDate, amounts);
        await AddSalaries(userId, start, month, amounts, skipped);

        // Only bonds are dated today. Salary always comes from earlier, completed months.
        var converted = await MoneyFlowConversion.SumByDayAsync(amounts, currency, new RateCalculationPeriod(start, day).FxStart, day, rateCache, logger,
            skipped, fillBeforeFirstRate: false);
        converted.Remove(day, out var bonds);
        // The lead-in lets the last known rate value foreign holdings until today's rate is published.
        var investments = await investmentValuationService.GetUserBalanceSeriesAsync(userId, currency, new RateCalculationPeriod(day, day).FxStart, day, skipped);
        var investableAssetsValue = Math.Round(bonds + (investments.GetValueOrDefault(day)?.Value ?? 0m), 2);
        var monthsUsed = converted.Keys.Select(date => (date.Year, date.Month)).Distinct().Count();
        decimal? averageMonthlySalary = monthsUsed == 0 ? null : Math.Round(converted.Values.Sum() / monthsUsed, 2);

        var sustainableMonthlyPaycheck = Math.Round(investableAssetsValue * annualWithdrawalRate / 12m, 2);
        decimal? incomeReplacementRatio = null;
        if (averageMonthlySalary is > 0)
            incomeReplacementRatio = Math.Round(sustainableMonthlyPaycheck / averageMonthlySalary.Value, 4);

        return new InvestmentPaycheckEstimate
        {
            AsOfDate = asOfDate,
            AnnualWithdrawalRate = annualWithdrawalRate,
            InvestableAssetsValue = investableAssetsValue,
            SustainableMonthlyPaycheck = sustainableMonthlyPaycheck,
            SalaryMonthsRequested = salaryMonths,
            SalaryMonthsUsed = monthsUsed,
            AverageMonthlySalary = averageMonthlySalary,
            IncomeReplacementRatio = incomeReplacementRatio,
            MissingBonds = missingBonds,
            MissingCurrencies = [.. skipped.Order(StringComparer.Ordinal)],
        };
    }

    private async Task<List<string>> AddBonds(int userId, DateTime asOfDate, List<MoneyFlowAmount> amounts)
    {
        List<string> missingBonds = [];
        var heldBonds = (await bondTransactionReader.GetPositions(userId, asOfDate)).Where(p => p.Value > 0m).ToList();
        if (heldBonds.Count == 0) return missingBonds;

        await PooledBondValuation.LoadDetailsAsync(bondDashboardContext, heldBonds);
        var date = DateOnly.FromDateTime(asOfDate);
        var valuation = new PooledBondValuation(bondDashboardContext, date);
        foreach (var position in heldBonds)
        {
            var details = bondDashboardContext.GetDetails(position.PartitionId);
            if (valuation.TryValueOnDay(position, date, out var value))
                amounts.Add(new(asOfDate, value, details.Currency));
            else
                missingBonds.Add(details.Name);
        }
        return missingBonds;
    }

    private async Task AddSalaries(int userId, DateTime start, DateTime endExclusive, List<MoneyFlowAmount> amounts, ISet<string> skipped)
    {
        var salaryLabel = await financialLabelsRepository.GetLabels().FirstOrDefaultAsync(x => x.Name.ToLower() == "salary");
        if (salaryLabel is null) return;

        var entries = await cashTransactionReader.GetLabeledEntries(userId, start, endExclusive, labelId: salaryLabel.Id);
        if (entries.Count == 0) return;

        var currencies = await currencyRepository.GetCurrencies().ToDictionaryAsync(c => c.Id);
        foreach (var entry in entries)
        {
            if (currencies.TryGetValue(entry.CurrencyId, out var source))
                amounts.Add(new(entry.PostingDate, entry.ValueChange, source));
            else
                skipped.Add($"Unknown currency #{entry.CurrencyId}");
        }
    }
}