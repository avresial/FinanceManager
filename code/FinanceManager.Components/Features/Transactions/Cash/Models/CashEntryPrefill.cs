namespace FinanceManager.Components.Features.Transactions.Cash.Models;

/// <summary>Values an add-cash form opens with, for an entry the user is expected to confirm rather than type.</summary>
public record CashEntryPrefill(decimal Amount, string CurrencyCode, DateOnly Date, string Description);