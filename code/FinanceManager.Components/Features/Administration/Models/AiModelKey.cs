namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>
/// A model of one provider. Names are compared the way the server matches order entries with stored models: case does
/// not matter.
/// </summary>
public sealed record AiModelKey(string Provider, string Model)
{
    /// <summary>Identifies the model in the page's markup, for dragging and for the focus.</summary>
    public string Id => $"{Provider}>{Model}";

    public bool Equals(AiModelKey? other) =>
        other is not null
        && Provider.Equals(other.Provider, StringComparison.OrdinalIgnoreCase)
        && Model.Equals(other.Model, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() => HashCode.Combine(
        StringComparer.OrdinalIgnoreCase.GetHashCode(Provider),
        StringComparer.OrdinalIgnoreCase.GetHashCode(Model));
}