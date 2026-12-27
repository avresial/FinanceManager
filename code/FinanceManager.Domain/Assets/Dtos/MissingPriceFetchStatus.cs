using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>The running or the last finished run. <see cref="DoneDays"/> is the sum of the filled, still missing and failed days.</summary>
/// <param name="FilledDays">Days that have a price now, also when another change saved it during the run.</param>
/// <param name="StillMissingDays">Days for which the source answered without a price.</param>
/// <param name="Message">Why the run waits or ended early.</param>
/// <param name="Problems">Reasons of the failed days.</param>
public sealed record MissingPriceFetchStatus(
    Guid Id,
    DateOnly Month,
    MarketDataProvider Provider,
    MissingPriceFetchState State,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? WaitingUntil,
    string? Message,
    int TotalListings,
    int DoneListings,
    int TotalDays,
    int FilledDays,
    int StillMissingDays,
    int FailedDays,
    IReadOnlyList<MissingPriceFetchProblem> Problems)
{
    public int DoneDays => FilledDays + StillMissingDays + FailedDays;
}