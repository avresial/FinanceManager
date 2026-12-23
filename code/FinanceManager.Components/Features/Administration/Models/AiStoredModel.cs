namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>A model saved with its provider.</summary>
public sealed class AiStoredModel(int id, string name, bool isEnabled)
{
    /// <summary>The id of a model this page has just added, which the API does not return.</summary>
    public const int UnknownId = 0;

    public int Id { get; set; } = id;
    public string Name { get; } = name;
    public bool IsEnabled { get; set; } = isEnabled;
}