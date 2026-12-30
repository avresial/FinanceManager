namespace FinanceManager.Contracts.Dashboard;

public sealed record MonthlyInvesting(DateOnly FirstMonth, decimal[] Amounts, int MonthsAveraged,
    int Streak, string[] SkippedCurrencies)
{
    public decimal Average => MonthsAveraged == 0 ? 0 : Amounts.Sum() / MonthsAveraged;
}