namespace FinanceManager.Components.Features.Transactions.Shared.Models;

/// <summary>A text of the Transactions chart and where it goes, in percent of the plot's width or height.</summary>
public sealed record TransactionValueChartMark(string Text, double Percent);