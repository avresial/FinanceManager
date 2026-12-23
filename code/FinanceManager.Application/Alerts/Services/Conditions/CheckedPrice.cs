namespace FinanceManager.Application.Alerts.Services.Conditions;

/// <summary>The price a payment was compared with, its own price, and whether the alert has reported the difference.</summary>
internal sealed record CheckedPrice(decimal From, decimal To, bool IsReported);