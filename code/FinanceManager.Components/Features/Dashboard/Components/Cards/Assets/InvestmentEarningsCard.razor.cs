using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using Microsoft.AspNetCore.Components;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;

public partial class InvestmentEarningsCard
{
    private string? _selectedKey;

    [Parameter] public string Height { get; set; } = DashboardCardGrid.CardHeight;
    [Parameter] public InvestmentEarningsCardModel? Model { get; set; }
    [Parameter] public Currency Currency { get; set; } = DefaultCurrency.PLN;
    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public bool HasError { get; set; }
    [Parameter] public EventCallback Retry { get; set; }

    private bool ShowsEarnings => Model is { Status: PortfolioReturnAttributionStatus.Available, Rows.Count: > 0 };

    // Without trades up to today there are none at all; without trades up to an earlier day there may be later ones.
    private bool HasNoInvestmentsYet =>
        Model!.Status == PortfolioReturnAttributionStatus.InsufficientData && Model.EndDate.Date >= DateTime.UtcNow.Date;

    private string Title => ShowsEarnings && Model!.Total.Earned < 0m ? "What you lost" : "What you earned";

    // The bars share one scale from the largest loss to the largest gain, and zero is always on it.
    private decimal LowestEarned => Math.Min(0m, Model!.Rows.Min(row => row.Earned));
    private decimal HighestEarned => Math.Max(0m, Model!.Rows.Max(row => row.Earned));

    // Every row gets the same amount column, wide enough for the longest amount.
    private string ListStyle =>
        $"--zero:{ToPercent(-LowestEarned)};--amount:{Model!.Rows.Max(row => MoneyFormatter.FormatSigned(row.Earned).Length)}ch";

    private void Toggle(string key) => _selectedKey = _selectedKey == key ? null : key;

    private string BarStyle(decimal earned) =>
        $"left:{ToPercent(Math.Min(0m, earned) - LowestEarned)};width:{ToPercent(Math.Abs(earned))}";

    private string ToPercent(decimal length)
    {
        var scale = HighestEarned - LowestEarned;
        return $"{(scale == 0m ? 0m : length / scale * 100m).ToString("0.###", CultureInfo.InvariantCulture)}%";
    }

    private static string Tone(decimal amount) => amount > 0m ? "gain" : amount < 0m ? "loss" : string.Empty;
    private static string FormatReturn(decimal fraction) => $"{MoneyFormatter.FormatSigned(fraction * 100m)}%";
    private static string FormatDays(int days) => days == 1 ? "1 day" : $"{days} days";
    private static string FormatPaidIn(decimal amount) =>
        $"You {(amount < 0m ? "took out" : "paid in")} {MoneyFormatter.FormatNumber(Math.Abs(amount))}";
}