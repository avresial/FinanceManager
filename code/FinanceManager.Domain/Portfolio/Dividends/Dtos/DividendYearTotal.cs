namespace FinanceManager.Domain.Portfolio.Dividends.Dtos;

public sealed record DividendYearTotal(int Year, decimal Amount, string? Currency, int ExcludedPayments);