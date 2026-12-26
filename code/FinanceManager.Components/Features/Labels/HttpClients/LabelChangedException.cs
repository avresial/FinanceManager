namespace FinanceManager.Components.Features.Labels.HttpClients;

/// <summary>The value the change expected to replace is not stored any more, so nothing was changed.</summary>
public sealed class LabelChangedException(string message) : InvalidOperationException(message);