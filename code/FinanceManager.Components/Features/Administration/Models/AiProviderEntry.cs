namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>A provider as the page shows it, with its models. Typed but unsaved settings are not in here.</summary>
public sealed class AiProviderEntry(AiProviderDto dto)
{
    /// <summary>Replaced by every change, while this entry stays the same for the parts of the page.</summary>
    public AiProviderDto Dto { get; set; } = dto;

    public string Name => Dto.ProviderName;
    public string DisplayName => Dto.DisplayName;
    public string DocsUrl => Dto.DocsUrl;
    public string BaseUrl => Dto.BaseUrl;
    public bool HasApiKey => Dto.HasApiKey;
    public int RequestTimeoutSeconds => Dto.RequestTimeoutSeconds;
    public bool IsEnabled => Dto.IsEnabled;

    /// <summary>GitHub Models signs in on the server and Ollama has no key, so only the other two can miss one.</summary>
    public bool NeedsApiKey => Name is "OpenRouter" or "LmStudio";

    /// <summary>GitHub Models answers through its SDK, which ignores the address.</summary>
    public bool UsesBaseUrl => Name is not "GitHub";

    public bool LacksApiKey => NeedsApiKey && !HasApiKey;
}