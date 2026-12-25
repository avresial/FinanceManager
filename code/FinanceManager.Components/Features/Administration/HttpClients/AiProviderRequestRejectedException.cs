namespace FinanceManager.Components.Features.Administration.HttpClients;

internal sealed class AiProviderRequestRejectedException(string reason) : InvalidOperationException(reason);
