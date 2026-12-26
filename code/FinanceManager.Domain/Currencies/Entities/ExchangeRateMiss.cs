namespace FinanceManager.Domain.Currencies.Entities;

public sealed record ExchangeRateMiss(string FromCurrency, string ToCurrency, DateTime Date, DateTime ConfirmedAtUtc)
{
    public string? ProviderFingerprint { get; init; }

    // Spread retries for dates confirmed together across a 61-day window.
    public bool IsValidAt(DateTime utcNow) =>
        utcNow < ConfirmedAtUtc.AddDays(60 + DateOnly.FromDateTime(Date).DayNumber % 61);
}