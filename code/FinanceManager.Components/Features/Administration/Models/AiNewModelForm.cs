namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>The form that adds a model to a provider, the only place where a model name is typed.</summary>
public sealed class AiNewModelForm(AiProviderEntry provider)
{
    public AiProviderEntry Provider { get; } = provider;
    public string Name { get; set; } = string.Empty;
    public string? Error { get; set; }
    public bool HasFailed { get; set; }
    public bool IsSaving { get; set; }

    /// <summary>Returns the model to store, or sets the error. The API accepts a name twice, so that is checked here.</summary>
    public AiModelKey? Validate(AiProvidersBoard board)
    {
        var key = new AiModelKey(Provider.Name, Name.Trim());
        Error = key.Model.Length == 0 ? "Enter the model name."
            : board.ModelsOf(Provider).Contains(key) ? $"{Provider.DisplayName} already has this model."
            : null;
        return Error is null ? key : null;
    }
}