using FinanceManager.Domain.Transactions.Bonds.Entities;

namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>The days a stored rate of a bond covers, as the card of the bond shows them.</summary>
/// <param name="Start">The first day, or null when the rate ends before the emission starts.</param>
/// <param name="LastDay">Null when the stored date cannot be read.</param>
/// <param name="IsUsed">False for a rate that never applies, which only older data can have.</param>
public sealed record BondRatePeriod(BondCalculationMethod Rate, DateOnly? Start, DateOnly? LastDay, bool IsUsed);