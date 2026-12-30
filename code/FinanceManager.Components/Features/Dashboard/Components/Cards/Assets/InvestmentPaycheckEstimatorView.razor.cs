using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Currencies.Entities;
using Microsoft.AspNetCore.Components;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;

public partial class InvestmentPaycheckEstimatorView
{
    private readonly string _group = $"withdrawal-{Guid.NewGuid():N}";
    private int _percent = 4;

    [Parameter] public string Height { get; set; } = "300px";
    [Parameter] public Currency Currency { get; set; } = DefaultCurrency.PLN;
    [Parameter] public InvestmentPaycheckSourceModel? Source { get; set; }
    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public bool HasError { get; set; }
    [Parameter] public EventCallback Retry { get; set; }

    private decimal Payout(int percent) => Math.Round(Source!.InvestableAssetsValue * percent / 1200m, 2);

    internal decimal MonthlyPaycheck => Payout(_percent);

    internal decimal? ReplacementRatio => Source?.AverageMonthlySalary is > 0
        ? Math.Round(MonthlyPaycheck / Source.AverageMonthlySalary.Value, 4)
        : null;

    private string SalaryDescription => $"{FormatCurrency(Source!.AverageMonthlySalary!.Value)} average salary over {Source.SalaryMonthsUsed} of {Source.SalaryMonthsRequested} months";

    private string FormatCurrency(decimal value) => MoneyFormatter.Format(value, Currency.ShortName);

    private static string BarLabel(decimal value) => value switch
    {
        >= 1_000_000m => (value / 1_000_000m).ToString("0.#'M'", CultureInfo.InvariantCulture),
        >= 10_000m => (value / 1000m).ToString("0.#'k'", CultureInfo.InvariantCulture),
        _ => value.ToString("N0", CultureInfo.InvariantCulture)
    };
}