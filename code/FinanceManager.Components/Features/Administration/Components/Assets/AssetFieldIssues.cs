namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>The validation problems of one form, ready to be tied to its inputs.</summary>
public sealed class AssetFieldIssues(string prefix, IEnumerable<AssetAddIssue> issues)
{
    private readonly Dictionary<string, string> _messages = issues.GroupBy(x => x.Field).ToDictionary(x => x.Key, x => x.First().Message);

    public static AssetFieldIssues None { get; } = new("asset", []);

    public string Id(string field) => $"{prefix}-{field}-error";

    public string? Message(string field) => _messages.GetValueOrDefault(field);

    /// <summary>Marks the input as invalid and names its message. Empty for a valid field.</summary>
    public Dictionary<string, object> Input(string field) => _messages.ContainsKey(field)
        ? new() { ["aria-invalid"] = "true", ["aria-describedby"] = Id(field) }
        : [];
}