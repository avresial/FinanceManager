namespace FinanceManager.Domain.Portfolio.Dividends.Dtos;

public sealed record DividendDay(DateOnly Date, string Currency, decimal Amount, int Count);