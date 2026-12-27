using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Transactions.Shared;
using System.Text.Json.Serialization;

namespace FinanceManager.Domain.Transactions.Bonds.Entities;

public class BondEntry(long entryId, DateTime postingDate, decimal valueChange, int bondDetailsId) : ILedgerEntry
{
    private const int _capitalizationDays = 365;
    private const int _accrualDecimalPlaces = 5;

    /// <summary>The decimal places bond units are stored with.</summary>
    public const int UnitDecimalPlaces = 2;

    /// <summary>False when storing the units would round them, which would let the pooled position drift from what was entered.</summary>
    public static bool HasStorableUnits(decimal units) => decimal.Round(units, UnitDecimalPlaces) == units;

    [JsonPropertyOrder(-2)]
    public int BondDetailsId { get; set; } = bondDetailsId;

    [JsonInclude]
    [JsonPropertyOrder(1)]
    public long EntryId { get; internal set; } = entryId;

    [JsonPropertyOrder(3)]
    public DateTime PostingDate { get; set; } = postingDate;

    [JsonPropertyOrder(-1)]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyOrder(6)]
    public ICollection<FinancialLabel> Labels { get; set; } = [];

    [JsonIgnore]
    public int UserId { get; set; }

    [JsonPropertyOrder(5)]
    public decimal ValueChange { get; set; } = valueChange;

    public void Update(BondEntry entry)
    {
        if (EntryId != entry.EntryId) throw new Exception("Entry id can not be changed.");

        PostingDate = entry.PostingDate;
        Description = entry.Description;
        ValueChange = entry.ValueChange;
        Labels = entry.Labels ?? [];
        BondDetailsId = entry.BondDetailsId;
    }

    public BondEntry GetCopy() => new(EntryId, PostingDate, ValueChange, BondDetailsId)
    {
        UserId = UserId,
        Description = Description,
        Labels = [.. Labels],
    };

    /// <summary>
    /// Daily value of <paramref name="units"/> accruing from <paramref name="anchorDate"/> through <paramref name="throughDate"/>.
    /// Shared by single entries and the remaining lots of owner-pooled positions. Each lot accrues from its own purchase date.
    /// Each day takes its rate from <see cref="BondRateSchedule"/>. A day with no active calculation method, such as any day after maturity, accrues nothing and keeps the last accrued value.
    /// A definition whose methods all have an unsupported date operator can never apply, so its later days stay unpriced.
    /// </summary>
    public static Dictionary<DateOnly, decimal> GetPrice(DateOnly anchorDate, decimal units, DateOnly throughDate, BondDetails bondDetails)
    {
        if (bondDetails.CalculationMethods.Count == 0) throw new InvalidOperationException($"{nameof(BondDetails.CalculationMethods)} can't be empty");

        var capitalization = BondDetails.Capitalization;
        switch (capitalization)
        {
            case Capitalization.Annual:
                Dictionary<DateOnly, decimal> result = [];
                decimal capital = units;
                decimal current = capital;
                result[anchorDate] = current * bondDetails.UnitValue;
                BondRateSchedule rates = new(bondDetails);
                for (var i = anchorDate.AddDays(1); i <= throughDate; i = i.AddDays(1))
                {
                    var calculation = rates.GetRate(i);
                    if (calculation is not null)
                    {
                        decimal change = DailyChange(capital, calculation.Rate);
                        current += change;

                        if ((i.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) - anchorDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)).Days % _capitalizationDays == 0)
                            capital = current;
                    }
                    else if (!rates.HasRates)
                    {
                        continue;
                    }

                    result[i] = current * bondDetails.UnitValue;
                }
                return result;

            default: throw new NotImplementedException($"Capitalization method {capitalization} is not implemented.");
        }
    }

    /// <summary>Returns the value on one day without materializing the intervening history.</summary>
    public static decimal GetClosingPrice(DateOnly anchorDate, decimal units, DateOnly date, BondDetails details)
    {
        if (date < anchorDate) return 0m;

        // Five decimal places at this magnitude fit comfortably in a decimal's 96-bit coefficient.
        const decimal exactAdditionLimit = 1e20m;
        if (BondDetails.Capitalization != Capitalization.Annual || date == anchorDate || date == DateOnly.MaxValue
            || details.CalculationMethods.Count == 0
            || units.Scale > _accrualDecimalPlaces || units is > exactAdditionLimit or < -exactAdditionLimit)
            return GetPrice(anchorDate, units, date, details).GetValueOrDefault(date);

        decimal current = units;
        decimal capital = units;
        decimal price = current * details.UnitValue;
        BondRateSchedule rates = new(details);
        if (!rates.HasRates) return 0m;

        int days = date.DayNumber - anchorDate.DayNumber;
        for (int day = 1; day <= days;)
        {
            var method = rates.GetRate(anchorDate.AddDays(day), out var rateEnd);
            if (method is null) break;

            int capitalizationDay = ((day - 1) / _capitalizationDays + 1) * _capitalizationDays;
            int lastDay = Math.Min(Math.Min(days, capitalizationDay), rateEnd.DayNumber - anchorDate.DayNumber);
            decimal change = DailyChange(capital, method.Rate);
            if (change is > exactAdditionLimit or < -exactAdditionLimit)
                return GetPrice(anchorDate, units, date, details).GetValueOrDefault(date);

            decimal next = current + change * (lastDay - day + 1);
            if (next is > exactAdditionLimit or < -exactAdditionLimit)
                return GetPrice(anchorDate, units, date, details).GetValueOrDefault(date);

            // Within a segment prices are monotonic, so checking both ends preserves overflow detection.
            current = next;
            price = current * details.UnitValue;
            if (lastDay == capitalizationDay) capital = current;
            day = lastDay + 1;
        }

        return price;
    }

    private static decimal DailyChange(decimal capital, decimal rate) =>
        Math.Round(capital * rate / _capitalizationDays, _accrualDecimalPlaces);

    public override string ToString() =>
    $"PostingDate: {PostingDate}, EntryId: {EntryId}, ValueChange: {ValueChange}, BondDetailsId: {BondDetailsId}, Description: {Description}";
}