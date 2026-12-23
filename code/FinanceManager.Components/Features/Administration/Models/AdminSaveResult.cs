using System.Net;
using System.Text.Json;

namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>Whether the API made a change and, when it refused, the reason it gave.</summary>
public sealed record AdminSaveResult(bool IsSaved, string? Reason = null)
{
    public static async Task<AdminSaveResult> From(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return new(true);
        // Only a conflict carries a sentence for the user; other failures describe the request.
        return new(false, response.StatusCode == HttpStatusCode.Conflict ? ReadReason(await response.Content.ReadAsStringAsync()) : null);
    }

    // The API answers with plain text, a JSON string or problem details, depending on how it refuses.
    private static string? ReadReason(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        if (body.TrimStart()[0] is not ('{' or '"')) return body.Trim();
        try
        {
            using var document = JsonDocument.Parse(body);
            var reason = document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.TryGetProperty("detail", out var detail) ? detail : default
                : document.RootElement;
            return reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}