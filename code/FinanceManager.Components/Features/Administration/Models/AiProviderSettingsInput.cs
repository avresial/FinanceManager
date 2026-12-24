namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>Checked settings of a provider to save.</summary>
/// <param name="NewApiKey">Null keeps the saved key.</param>
public sealed record AiProviderSettingsInput(string BaseUrl, string? NewApiKey, int TimeoutSeconds);