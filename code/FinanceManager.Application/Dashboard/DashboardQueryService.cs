using FinanceManager.Application.MoneyFlow.Assets;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.MoneyFlow.LabelsValue;
using FinanceManager.Application.MoneyFlow.NetWorth;
using FinanceManager.Application.MoneyFlow.Spending;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Shared;

namespace FinanceManager.Application.Dashboard;

/// <summary>
/// Read/query service that composes the dashboard first-paint data from the
/// existing per-card services into a single <see cref="DashboardOverviewDto"/>.
/// The underlying services share a scoped EF Core DbContext, which is not
/// thread-safe, so the queries are awaited sequentially rather than in parallel.
/// </summary>
public class DashboardQueryService(
    INetWorthService netWorthService,
    ILabelsValueService labelsValueService,
    IBalanceService balanceService,
    IAssetsService assetsService,
    ILiabilitiesService liabilitiesService,
    IExpenseDistributionService expenseDistributionService,
    ICurrencyRepository currencyRepository) : IDashboardQueryService
{
    internal async Task<DashboardOverviewDto?> RefreshAssetsDistribution(
        DashboardOverviewDto overview, CancellationToken cancellationToken)
    {
        var currency = await currencyRepository.GetCurrency(overview.CurrencyId, cancellationToken);
        if (currency is null) return null;

        var assets = await assetsService.GetEndAssetsDistribution(overview.UserId, currency, overview.EndDate, cancellationToken);

        // HybridCache can share this instance across callers: never mutate the cached overview.
        return new DashboardOverviewDto
        {
            UserId = overview.UserId,
            CurrencyId = overview.CurrencyId,
            StartDate = overview.StartDate,
            EndDate = overview.EndDate,
            NetWorthSeries = overview.NetWorthSeries,
            NetWorthSkippedCurrencies = overview.NetWorthSkippedCurrencies,
            NetCashFlowSeries = overview.NetCashFlowSeries,
            NetCashFlowSkippedCurrencies = overview.NetCashFlowSkippedCurrencies,
            ClosingBalanceSeries = overview.ClosingBalanceSeries,
            ClosingBalanceSkippedCurrencies = overview.ClosingBalanceSkippedCurrencies,
            LiabilitiesPerType = overview.LiabilitiesPerType,
            LiabilitiesPerPosition = overview.LiabilitiesPerPosition,
            LabelsValue = overview.LabelsValue,
            LabelsSkippedCurrencies = overview.LabelsSkippedCurrencies,
            AssetsPerType = assets.PerType,
            AssetsPerPosition = assets.PerPosition,
            ExpenseDistribution = overview.ExpenseDistribution,
        };
    }

    public async Task<DashboardOverviewDto?> GetOverview(int userId, int currencyId, DateTime start, DateTime end, CancellationToken cancellationToken = default)
    {
        using var cutoff = DashboardReadCutoff.Enter(end == UtcDay.EndOf(DateTime.UtcNow) ? end : null);
        var currency = await currencyRepository.GetCurrency(currencyId, cancellationToken);
        if (currency is null) return null;

        var cashReads = new DashboardCashReads();
        HashSet<string> skippedNetWorth = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> skippedClosingBalance = new(StringComparer.OrdinalIgnoreCase);
        var netWorth = await (netWorthService is NetWorthService netWorthCalculator
            ? netWorthCalculator.GetNetWorthSeries(userId, currency, start, end, skippedNetWorth, cancellationToken, cashReads)
            : netWorthService.GetNetWorthSeries(userId, currency, start, end, skippedNetWorth, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        HashSet<string> skippedCurrencies = new(StringComparer.OrdinalIgnoreCase);
        var balanceCalculator = balanceService as BalanceService;
        var netCashFlow = await (balanceCalculator?.GetNetCashFlow(userId, currency, start, end, skippedCurrencies, cancellationToken, cashReads)
            ?? balanceService.GetNetCashFlow(userId, currency, start, end, skippedCurrencies, cancellationToken));
        var closingBalance = await (balanceCalculator?.GetClosingBalance(userId, currency, start, end, skippedClosingBalance, cancellationToken, cashReads)
            ?? balanceService.GetClosingBalance(userId, currency, start, end, skippedClosingBalance, cancellationToken));
        var liabilitiesCalculator = liabilitiesService as LiabilitiesService;
        var liabilitiesPerType = await (liabilitiesCalculator?.GetEndLiabilitiesPerType(userId, end, cashReads)
            ?? liabilitiesService.GetEndLiabilitiesPerType(userId, start, end)).ToListAsync(cancellationToken);
        var liabilitiesPerPosition = await (liabilitiesCalculator?.GetEndLiabilitiesPerPosition(userId, end, cashReads)
            ?? liabilitiesService.GetEndLiabilitiesPerPosition(userId, start, end)).ToListAsync(cancellationToken);
        var expenseDistribution = await (expenseDistributionService is ExpenseDistributionService expenses
            ? expenses.GetExpenseDistribution(userId, currency, start, end, cancellationToken, cashReads)
            : expenseDistributionService.GetExpenseDistribution(userId, currency, start, end, cancellationToken));
        HashSet<string> skippedLabels = new(StringComparer.OrdinalIgnoreCase);
        var labelsValue = await (labelsValueService is LabelsValueService labels
            ? labels.GetLabelsValue(userId, currency, end, skippedLabels, cancellationToken, cashReads)
            : labelsValueService.GetLabelsValue(userId, currency, end, skippedLabels, cancellationToken));
        var assets = await (assetsService is AssetsService assetsCalculator
            ? assetsCalculator.GetEndAssetsDistribution(userId, currency, end, cancellationToken, cashReads)
            : assetsService.GetEndAssetsDistribution(userId, currency, end, cancellationToken));

        cancellationToken.ThrowIfCancellationRequested();

        return new DashboardOverviewDto
        {
            UserId = userId,
            CurrencyId = currencyId,
            StartDate = start,
            EndDate = end,
            NetWorthSeries = [.. netWorth.OrderBy(x => x.DateTime)],
            NetWorthSkippedCurrencies = [.. skippedNetWorth.Order(StringComparer.OrdinalIgnoreCase)],
            NetCashFlowSeries = netCashFlow,
            NetCashFlowSkippedCurrencies = [.. skippedCurrencies.Order(StringComparer.OrdinalIgnoreCase)],
            ClosingBalanceSeries = closingBalance,
            ClosingBalanceSkippedCurrencies = [.. skippedClosingBalance.Order(StringComparer.OrdinalIgnoreCase)],
            LiabilitiesPerType = liabilitiesPerType,
            LiabilitiesPerPosition = liabilitiesPerPosition,
            LabelsValue = labelsValue,
            LabelsSkippedCurrencies = [.. skippedLabels.Order(StringComparer.OrdinalIgnoreCase)],
            AssetsPerType = assets.PerType,
            AssetsPerPosition = assets.PerPosition,
            ExpenseDistribution = expenseDistribution,
        };
    }
}