namespace FinanceManager.Domain.Labels.Entities;

public class RecurringTransactionResult(string name, decimal value)
{
    public Guid PatternId { get; set; }
    public string Name { get; set; } = name;
    public decimal Value { get; set; } = value;

    /// <summary>Code of the currency of every amount here, except charges that say otherwise themselves.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>Null when the amounts are in the currency they were charged in.</summary>
    public RecurringOriginalAmounts? Original { get; set; }
    public RecurringCadence Cadence { get; set; } = RecurringCadence.Monthly;
    public DateTime LastChargeDate { get; set; }
    public DateTime NextExpectedChargeDate { get; set; }
    public decimal LastAmount { get; set; }
    public decimal PreviousAmount { get; set; }

    /// <summary>Date of the first charge at the current price; null without a price change larger than the grouping tolerance.</summary>
    public DateTime? CurrentPriceSince { get; set; }
    public decimal PriceDelta => LastAmount - PreviousAmount;

    /// <summary>Decided in the currency of the charges, so neither an exchange rate nor rounding can cause or hide it.</summary>
    public bool HasPriceIncrease => (Original?.PriceDelta ?? PriceDelta) > 0m;
    public decimal MonthlyCost { get; set; }
    public decimal AnnualCost { get; set; }
    public bool IsIncome { get; set; }
    public bool IsMuted { get; set; }
    public bool IsCancelled { get; set; }
    public bool IsFlaggedForReview { get; set; }
    public List<RecurringTransactionEntryReference> Entries { get; set; } = [];

    /// <summary>Every recorded charge of the series inside the detection window, oldest first.</summary>
    public List<RecurringCharge> Charges { get; set; } = [];

    // Required for JSON deserialization.
    public RecurringTransactionResult() : this(string.Empty, 0m) { }
}