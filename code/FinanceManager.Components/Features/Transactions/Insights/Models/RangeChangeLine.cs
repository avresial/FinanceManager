using FinanceManager.Domain.Dashboard.Dtos;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

/// <summary>One line of the Range change card: the net change of one kind in one currency, or in units for bonds (<see cref="Currency"/> null).</summary>
public sealed record RangeChangeLine(TransactionKind Kind, string? Currency, decimal Net, int Count);