using FinanceManager.Domain.Alerts.Enums;

namespace FinanceManager.Domain.Transactions.Cash.Dtos;

/// <summary>
/// Outflows in one currency on or after <paramref name="Start"/>, matching either a label ID
/// or a comparison of the positive outflow amount against <paramref name="AmountThreshold"/>.
/// </summary>
public sealed record CashAlertOutflowFilter(DateTime Start, int CurrencyId, int? LabelId = null,
    AlertComparisonOperator? AmountComparison = null, decimal AmountThreshold = 0);