namespace FinanceManager.Components.Features.TransactionRules.Models;

/// <summary>How the form offers an amount condition: one amount to compare with, or a range.</summary>
public enum AmountMatch
{
    LessThan,
    AtMost,
    EqualTo,
    AtLeast,
    MoreThan,
    Between,
}