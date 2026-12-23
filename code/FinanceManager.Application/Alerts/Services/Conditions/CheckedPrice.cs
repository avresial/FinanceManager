namespace FinanceManager.Application.Alerts.Services.Conditions;

/// <summary>The price a payment differs from, and whether the alert has reported that.</summary>
internal sealed record CheckedPrice(decimal From, bool IsReported);