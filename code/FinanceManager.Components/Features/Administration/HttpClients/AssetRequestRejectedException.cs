namespace FinanceManager.Components.Features.Administration.HttpClients;

public sealed class AssetRequestRejectedException(string message, string? reason = null) : InvalidOperationException(message)
{
    public string? Reason { get; } = reason;
}