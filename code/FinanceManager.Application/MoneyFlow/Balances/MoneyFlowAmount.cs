using FinanceManager.Domain.Currencies.Entities;

namespace FinanceManager.Application.MoneyFlow.Balances;

/// <summary>A signed flow or held balance in its native currency, dated for conversion.</summary>
internal sealed record MoneyFlowAmount(DateTime Date, decimal Amount, Currency Currency);