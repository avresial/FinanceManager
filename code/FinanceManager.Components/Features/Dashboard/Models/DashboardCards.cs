namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>Stable identifier and heading of a dashboard card the user can hide or move.</summary>
public sealed record DashboardCardDescriptor(string Id, string Title);

/// <summary>
/// Registry of the dashboard cards the user can arrange. The ids are persisted in the user's
/// preferences, so they must stay stable. Titles match the headings the cards show, because
/// arrange mode shows a card by its title alone.
/// </summary>
public static class DashboardCards
{
    public const string NetWorth = "net-worth";
    public const string NetCashFlow = "net-cash-flow";
    public const string SavingsRate = "savings-rate";
    public const string ClosingBalance = "closing-balance";
    public const string Liabilities = "liabilities";
    public const string Labels = "labels";
    public const string Assets = "assets";
    public const string Expenses = "expenses";
    public const string Insights = "insights";
    public const string FinancialAlerts = "financial-alerts";
    public const string RecurringTransactions = "recurring-transactions";
    public const string TransactionLog = "transaction-log";
    public const string CashFlowForecast = "cash-flow-forecast";

    /// <summary>All customizable cards. Their default order is the one the Dashboard page lists them in.</summary>
    public static readonly IReadOnlyList<DashboardCardDescriptor> All =
    [
        new(NetWorth, "Net worth over time"),
        new(NetCashFlow, "Net cash flow"),
        new(SavingsRate, "Savings rate"),
        new(ClosingBalance, "Closing balance"),
        new(Liabilities, "Liabilities distribution"),
        new(Labels, "Money by label"),
        new(Assets, "Assets distribution"),
        new(Expenses, "Expense distribution"),
        new(Insights, "Insights"),
        new(FinancialAlerts, "Alerts"),
        new(RecurringTransactions, "Recurring transactions"),
        new(TransactionLog, "Transaction log"),
        new(CashFlowForecast, "Cash flow forecast"),
    ];
}