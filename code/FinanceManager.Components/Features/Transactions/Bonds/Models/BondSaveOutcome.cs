namespace FinanceManager.Components.Features.Transactions.Bonds.Models;

/// <summary>What is known about a change to a bond after the API was asked for it.</summary>
public enum BondSaveOutcome
{
    /// <summary>The API confirmed it.</summary>
    Saved,
    /// <summary>The API turned it down, so nothing has changed.</summary>
    Refused,
    /// <summary>The bond or the rate does not exist any more, so nothing has changed.</summary>
    Missing,
    /// <summary>The answer was lost or the server failed on the way, so the change may have been made.</summary>
    Unconfirmed,
}