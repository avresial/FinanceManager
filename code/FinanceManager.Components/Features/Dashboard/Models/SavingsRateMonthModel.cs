namespace FinanceManager.Components.Features.Dashboard.Models;

public sealed record SavingsRateMonthModel(DateOnly Month, decimal Salary, decimal Spending, decimal Invested);