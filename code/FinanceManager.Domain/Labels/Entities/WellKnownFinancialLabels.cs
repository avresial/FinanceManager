namespace FinanceManager.Domain.Labels.Entities;

public static class WellKnownFinancialLabels
{
    // Sentinel applied by the AI label setter when no real category fits an entry.
    // Without this, those entries stay unlabelled and get re-queued forever.
    public const string NoMatch = "No matching label";

    // Income of the savings rate and the investment rate, which find it by name, so it cannot be renamed or deleted.
    public const string Salary = "Salary";

    public static bool IsSalary(string name) => name.Equals(Salary, StringComparison.OrdinalIgnoreCase);
}