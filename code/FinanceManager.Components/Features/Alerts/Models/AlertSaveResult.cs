using FinanceManager.Domain.Alerts.Dtos;
using System.Net;

namespace FinanceManager.Components.Features.Alerts.Models;

/// <param name="Alert">The alert as it was saved, for a change that answers with it.</param>
public sealed record AlertSaveResult(AlertSaveStatus Status, FinancialAlertDto? Alert = null)
{
    /// <summary>Only a refusal guarantees that nothing has changed; a server error can come after the change was made.</summary>
    public static AlertSaveResult From(HttpStatusCode status) => new(status switch
    {
        >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices => AlertSaveStatus.Saved,
        HttpStatusCode.NotFound => AlertSaveStatus.Gone,
        >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError => AlertSaveStatus.Refused,
        _ => AlertSaveStatus.Unknown
    });
}