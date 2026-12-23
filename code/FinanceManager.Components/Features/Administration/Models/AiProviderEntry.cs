namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>A provider as it is saved, with its models. Typed but unsaved settings are not in here.</summary>
public sealed class AiProviderEntry(AiProviderDto dto)
{
    public string Name { get; } = dto.ProviderName;
    public string DisplayName { get; } = dto.DisplayName;
    public string DocsUrl { get; } = dto.DocsUrl;
    public string BaseUrl { get; set; } = dto.BaseUrl;
    public bool HasApiKey { get; set; } = dto.HasApiKey;
    public int RequestTimeoutSeconds { get; set; } = dto.RequestTimeoutSeconds;
    public bool IsEnabled { get; set; } = dto.IsEnabled;
    public List<AiStoredModel> Models { get; } =
        [.. dto.Models.Select(model => new AiStoredModel(model.Id, model.ModelName.Trim(), model.IsEnabled))];

    /// <summary>GitHub Models signs in on the server and Ollama has no key, so only the other two can miss one.</summary>
    public bool NeedsApiKey => Name is "OpenRouter" or "LmStudio";

    /// <summary>GitHub Models answers through its SDK, which ignores the address.</summary>
    public bool UsesBaseUrl => Name is not "GitHub";

    public bool LacksApiKey => NeedsApiKey && !HasApiKey;

    /// <summary>The API accepts the same name twice, so one model can be stored more than once.</summary>
    public List<AiStoredModel> StoredAs(string model) =>
        [.. Models.Where(stored => stored.Name.Equals(model, StringComparison.OrdinalIgnoreCase))];
}