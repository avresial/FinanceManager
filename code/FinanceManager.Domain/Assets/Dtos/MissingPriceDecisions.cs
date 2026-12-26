using FinanceManager.Domain.Assets.Entities;
using System.Text.Json.Serialization;

namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>Set or undo decisions for up to 10,000 listing/day and exchange/day pairs in one month.</summary>
public sealed record MissingPriceDecisions(
    [property: JsonRequired] bool Apply,
    IReadOnlyList<ExchangePriceClosure> Closures,
    IReadOnlyList<AcceptedPriceDay> AcceptedDays)
{
    public const int MaxRows = 10_000;
}