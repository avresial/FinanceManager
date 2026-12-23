namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>The form that adds a model to the order: a provider, then one of its models.</summary>
public sealed class AiAddForm
{
    public AiProviderEntry? Provider { get; private set; }
    public AiModelKey? Model { get; private set; }
    public string? Error { get; set; }
    /// <summary>Why the model was not saved.</summary>
    public string? Problem { get; set; }
    public bool IsSaving { get; set; }

    /// <summary>A provider with one model left needs no second choice.</summary>
    public void Choose(AiProviderEntry? provider, AiProvidersBoard board)
    {
        Provider = provider;
        Choose(provider is not null && board.FreeModelsOf(provider) is [var only] ? only : null);
    }

    public void Choose(AiModelKey? model)
    {
        Model = model;
        Error = null;
        Problem = null;
    }
}