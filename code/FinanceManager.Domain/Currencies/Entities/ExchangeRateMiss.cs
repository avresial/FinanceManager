namespace FinanceManager.Domain.Currencies.Entities;

public sealed record ExchangeRateMiss(string FromCurrency, string ToCurrency, DateTime Date, DateTime ConfirmedAtUtc)
{
    // A provider added or repointed later is asked within four weeks. Retries spread over two weeks by 90-day blocks of rate
    // dates: neighbouring days expire together, so one range request covers them.
    public bool IsValidAt(DateTime utcNow) =>
        utcNow < ConfirmedAtUtc.AddDays(14 + DateOnly.FromDateTime(Date).DayNumber / 90 % 15);
}