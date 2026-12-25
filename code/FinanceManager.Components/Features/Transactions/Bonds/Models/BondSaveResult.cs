using FinanceManager.Domain.Transactions.Bonds.Entities;
using System.Net;

namespace FinanceManager.Components.Features.Transactions.Bonds.Models;

/// <param name="Bond">The bond as it is stored now; null when it was deleted or the change was not saved.</param>
/// <param name="Reason">Why the API turned the change down, written for the user.</param>
public sealed record BondSaveResult(BondSaveOutcome Outcome, BondDetails? Bond = null, string? Reason = null)
{
    /// <summary>What a failed answer guarantees. Anything that can come after the change was made leaves it open.</summary>
    public static BondSaveOutcome From(HttpStatusCode status) => status switch
    {
        HttpStatusCode.NotFound => BondSaveOutcome.Missing,
        HttpStatusCode.RequestTimeout => BondSaveOutcome.Unconfirmed,
        >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError => BondSaveOutcome.Refused,
        _ => BondSaveOutcome.Unconfirmed,
    };
}