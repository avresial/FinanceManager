using FinanceManager.Domain.Currencies.Entities;

namespace FinanceManager.Application.MoneyFlow.Balances;

/// <summary>One signed flow on a posting day, in the currency it was booked in.</summary>
internal sealed record MoneyFlowAmount(DateTime Date, decimal Amount, Currency Currency);