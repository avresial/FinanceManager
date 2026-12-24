using FinanceManager.Domain.Shared;
using System.Globalization;
using System.Text.Json.Serialization;

namespace FinanceManager.Domain.Transactions.Bonds.Entities;

public record BondCalculationMethod
{
    /// <summary>How <see cref="DateValue"/> is written. Older rows can hold something else.</summary>
    public const string DateFormat = "yyyy-MM-dd";

    public int Id { get; init; }

    [JsonIgnore]
    public BondDetails? BondDetails { get; init; }

    public DateOperator DateOperator { get; set; } = DateOperator.UntilDate;
    public string DateValue { get; set; } = string.Empty;
    /// <summary>The annual rate as a fraction: 0.05 is 5%.</summary>
    public decimal Rate { get; set; }

    /// <summary>The last day this rate can apply, or null when the stored date cannot be read.</summary>
    public DateOnly? GetLastDay() =>
        DateOnly.TryParseExact(DateValue, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
        || DateOnly.TryParse(DateValue, out day) ? day : null;
}