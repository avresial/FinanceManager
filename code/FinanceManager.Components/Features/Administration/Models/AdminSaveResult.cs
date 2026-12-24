using System.Net;

namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>Whether the API made a change and, when it refused, the reason it gave.</summary>
/// <param name="IsUnknown">Not confirmed: the answer was lost or the server failed on the way, so the change may have been made.</param>
public sealed record AdminSaveResult(bool IsSaved, string? Reason = null, bool IsUnknown = false)
{
    public static async Task<AdminSaveResult> From(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return new(true);
        if (!IsRefusal(response.StatusCode)) return new(false, IsUnknown: true);
        // Only a conflict carries a sentence for the user; other failures describe the request.
        var reason = response.StatusCode == HttpStatusCode.Conflict ? (await response.Content.ReadAsStringAsync()).Trim(' ', '"') : null;
        return new(false, string.IsNullOrEmpty(reason) ? null : reason);
    }

    /// <summary>Only these answers guarantee that nothing has changed; a server error can come after the change was made.</summary>
    public static bool IsRefusal(HttpStatusCode? status) => status is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError;
}