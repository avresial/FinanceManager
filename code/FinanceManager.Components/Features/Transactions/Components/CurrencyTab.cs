namespace FinanceManager.Components.Features.Transactions.Components;

/// <summary>One tab of <see cref="CurrencyTabs"/>. The sign of <paramref name="Change"/> colors <paramref name="ChangeText"/>.</summary>
public sealed record CurrencyTab(string Currency, string Amount, string ChangeText, decimal Change);