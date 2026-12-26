using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.TransactionRules.Models;

namespace FinanceManager.Components.Features.TransactionRules.Models;

/// <summary>The transaction somebody tries the rules on. It stays while the page is open.</summary>
public sealed class ExampleTransaction
{
    public string Contractor { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    /// <summary>The amount as it was typed.</summary>
    public string Amount { get; set; } = "100.00";
    public TransactionDirection Direction { get; set; } = TransactionDirection.Expense;

    /// <summary>What to ask the server, or null while the amount is none.</summary>
    public TransactionRulePreviewFacts? ToFacts() =>
        AmountInput.Parse(Amount) is >= 0 and decimal amount ? new(Contractor, Description, amount, Direction, []) : null;
}