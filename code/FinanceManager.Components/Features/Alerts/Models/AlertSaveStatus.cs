namespace FinanceManager.Components.Features.Alerts.Models;

/// <summary>What the API said about a change to an alert.</summary>
public enum AlertSaveStatus
{
    Saved,
    /// <summary>Refused, so nothing has changed.</summary>
    Refused,
    /// <summary>The alert does not exist any more.</summary>
    Gone,
    /// <summary>Not confirmed: the answer was lost or the server failed on the way, so the change may have been made.</summary>
    Unknown
}