namespace FinanceManager.Components.Features.TransactionRules.HttpClients;

/// <summary>The API refused to save a rule. The message says why and is meant for the user.</summary>
public sealed class TransactionRuleRefusedException(string message) : Exception(message);