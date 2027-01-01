using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Components.Features.Transactions.Shared.Models;

/// <summary>One amount of the Transactions chart header, drawn in <paramref name="Color"/>.</summary>
/// <param name="IsOwed">Cash below zero, which is striped and taken off the top of the other parts.</param>
public sealed record TransactionValuePart(string Name, TransactionKindDto Kind, string Color, bool IsOwed = false)
{
    /// <summary>The part's amount on a day; null when it is held but can't be valued.</summary>
    public decimal? On(TransactionDailyValuePointDto point) => Kind switch
    {
        TransactionKindDto.Cash => IsOwed ? point.CashOwed : point.Cash,
        TransactionKindDto.Bond => point.Bonds,
        _ => point.Investments,
    };
}