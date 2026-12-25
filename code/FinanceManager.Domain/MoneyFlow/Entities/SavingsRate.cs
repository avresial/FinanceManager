namespace FinanceManager.Domain.MoneyFlow.Entities;

public class SavingsRate
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }

    public decimal Salary { get; set; }
    public decimal Spending { get; set; }

    /// <summary>Outflows classified as Investment. They are not part of <see cref="Spending"/>.</summary>
    public decimal Invested { get; set; }

    public decimal Saved => Salary - Spending;

    /// <summary>Salary neither spent nor invested; negative when both together exceed the salary.</summary>
    public decimal Left => Saved - Invested;

    /// <summary>A rate is undefined when no salary, or a net negative one, landed in the period.</summary>
    public bool HasRate => Salary > 0;

    public decimal? GetPercentage() => HasRate ? Saved / Salary : null;
}