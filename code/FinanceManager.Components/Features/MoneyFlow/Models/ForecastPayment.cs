using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>One expected income or payment. <paramref name="IsRepeat"/> marks an amount that the same pattern already had the time before.</summary>
public sealed record ForecastPayment(Guid PatternId, string Name, decimal Amount, RecurringCadence Cadence, DateOnly Date, int Offset, bool IsRepeat)
{
    public bool IsIncome => Amount > 0m;
}