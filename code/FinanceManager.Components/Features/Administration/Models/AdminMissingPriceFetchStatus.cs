using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Components.Features.Administration.Models;

public sealed record AdminMissingPriceFetchStatus(
    Guid Id,
    DateOnly Month,
    MarketDataProvider Provider,
    string State,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? WaitingUntil,
    string? Message,
    int TotalListings,
    int DoneListings,
    int TotalDays,
    int FilledDays,
    int StillMissingDays,
    int FailedDays)
{
    public int DoneDays => FilledDays + StillMissingDays + FailedDays;
    public bool IsActive => State is "Running" or "Waiting" or "Stopping";
}