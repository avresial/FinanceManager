using FinanceManager.Components.Features.Transactions.Bonds.Models;
using FinanceManager.Domain.Transactions.Bonds.Entities;

namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>One change to a bond: how it is asked for, how to tell whether the stored bond shows it, and what follows.</summary>
/// <param name="Send">Asks the API for it.</param>
/// <param name="Read">Reads the bond again when the answer was lost; null when there is no such bond.</param>
/// <param name="IsMade">Whether the bond read again shows the change. That does not tell who made it.</param>
/// <param name="OnMade">What follows once the API has confirmed it.</param>
/// <param name="Retry">Tries again with what is typed by then.</param>
public sealed record BondChange(
    Func<CancellationToken, Task<BondSaveResult>> Send,
    Func<CancellationToken, Task<BondDetails?>> Read,
    Func<BondDetails, bool> IsMade,
    Func<BondDetails?, Task> OnMade,
    Func<Task> Retry)
{
    public bool IsDeletion { get; init; }
    /// <summary>
    /// A bond that is being created has no number yet. After a lost answer nothing read can prove or disprove that it was created:
    /// one with the same content can be somebody else's.
    /// </summary>
    public bool IsCreation { get; init; }
}