using System.Net;

namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>Whether the API made a change and, when it refused, the reason it gave.</summary>
public sealed record AdminSaveResult(bool IsSaved, string? Reason = null)
{
    public static async Task<AdminSaveResult> From(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return new(true);
        // Only a conflict carries a sentence for the user; other failures describe the request.
        var reason = response.StatusCode == HttpStatusCode.Conflict ? (await response.Content.ReadAsStringAsync()).Trim(' ', '"') : null;
        return new(false, string.IsNullOrEmpty(reason) ? null : reason);
    }
}