namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>A button that was pressed on the AI providers page.</summary>
/// <param name="Provider">The provider it is about, if any.</param>
/// <param name="Key">The model it is about, if any.</param>
public sealed record AiPress(AiPressKind Kind, string? Provider = null, AiModelKey? Key = null)
{
    /// <summary>Another press in the same spot moves the same model again.</summary>
    public bool Repeats => Kind is AiPressKind.MoveUp or AiPressKind.MoveDown;

    /// <summary>Another press in the same spot must not remove the model that took the place.</summary>
    public bool Removes => Kind is AiPressKind.RemoveFromOrder or AiPressKind.RemoveFromProvider;
}