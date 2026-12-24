using FinanceManager.Domain.Labels.Entities;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FinanceManager.Application.TransactionRules;

/// <summary>The label names inside a rule's stored actions. Conditions never refer to labels.</summary>
internal static class TransactionRuleLabelNames
{
    /// <summary>
    /// Replaces <paramref name="oldName"/> in the label actions and leaves everything else as stored. Returns false, so the rule
    /// is not rewritten, when the name is not used or the JSON cannot be read.
    /// </summary>
    public static bool TryRename(string actionsJson, string oldName, string newName, out string renamedJson)
    {
        renamedJson = actionsJson;
        try
        {
            if (JsonNode.Parse(actionsJson) is not JsonArray actions)
                return false;

            var changed = false;
            foreach (var action in actions.OfType<JsonObject>())
            {
                if (IsLabelAction(action) && Property(action, "labels") is JsonArray labels)
                    changed |= Rename(labels, oldName, newName);
            }

            if (changed)
                renamedJson = actions.ToJsonString();
            return changed;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // ArgumentException: an object that repeats a property name.
            return false;
        }
    }

    // The same type names and property casing the runtime builder accepts.
    private static bool IsLabelAction(JsonObject action) =>
        Property(action, "type") is JsonValue type && type.TryGetValue(out string? name)
        && name.Trim().ToLowerInvariant() is "setlabels" or "labels";

    private static JsonNode? Property(JsonObject node, string name) =>
        node.FirstOrDefault(property => string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool Rename(JsonArray labels, string oldName, string newName)
    {
        var comparer = FinancialLabelNames.Comparer;
        if (!labels.Any(label => Names(label, oldName)))
            return false;

        var listed = false;
        for (var index = 0; index < labels.Count; index++)
        {
            if (!Names(labels[index], oldName) && !Names(labels[index], newName))
                continue;

            // The rule may already list the new name; keep it once.
            if (listed)
                labels.RemoveAt(index--);
            else
                labels[index] = JsonValue.Create(newName);
            listed = true;
        }

        return true;

        bool Names(JsonNode? label, string name) =>
            label is JsonValue value && value.TryGetValue(out string? text) && comparer.Equals(text, name);
    }
}