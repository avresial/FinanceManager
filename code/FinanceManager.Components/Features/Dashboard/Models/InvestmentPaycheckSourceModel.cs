using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>Only the source facts that determine the estimator card's rate-independent content.</summary>
public sealed record InvestmentPaycheckSourceModel(
    decimal InvestableAssetsValue,
    int SalaryMonthsRequested,
    int SalaryMonthsUsed,
    decimal? AverageMonthlySalary,
    string? MissingBondNames = null,
    string? MissingCurrencies = null)
{
    public static InvestmentPaycheckSourceModel FromEstimate(InvestmentPaycheckEstimate estimate) => new(
        estimate.InvestableAssetsValue,
        estimate.SalaryMonthsRequested,
        estimate.SalaryMonthsUsed,
        estimate.AverageMonthlySalary,
        estimate.MissingBonds.Count == 0 ? null : string.Join(", ", estimate.MissingBonds.Distinct().Order(StringComparer.Ordinal)),
        estimate.MissingCurrencies.Count == 0 ? null : string.Join(", ", estimate.MissingCurrencies.Distinct().Order(StringComparer.Ordinal)));
}