namespace FinanceManager.Domain.Currencies.Entities;

public sealed record ExchangeRateMiss(string FromCurrency, string ToCurrency, DateTime Date);