using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace FinanceManager.Domain.Transactions.Bonds.Entities;

public class BondDetails
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public DateOnly StartEmissionDate { get; set; }
    public DateOnly EndEmissionDate { get; set; }
    public required BondType Type { get; set; }
    public required Currency Currency { get; set; }
    public decimal UnitValue { get; set; } = 100m;
    public List<BondCalculationMethod> CalculationMethods { get; set; } = [];
    public static Capitalization Capitalization => Capitalization.Annual;

    /// <summary>Advances with each saved change, including rate changes and Undo.</summary>
    public long Revision { get; set; }

    /// <summary>Identifies the content and revision the administrator saw.</summary>
    public string Version
    {
        get
        {
            IEnumerable<object?> content =
            [
                Id, Name, Issuer, StartEmissionDate.DayNumber, EndEmissionDate.DayNumber, (int)Type, Currency?.Id, ToText(UnitValue),
                .. CalculationMethods.OrderBy(rate => rate.Id).SelectMany(rate => new object?[] { rate.Id, (int)rate.DateOperator, rate.DateValue, ToText(rate.Rate) }),
            ];
            // With its length before it, no text can look like the end of one part and the start of the next.
            var text = string.Concat(content.Select(part => Convert.ToString(part, CultureInfo.InvariantCulture) ?? string.Empty).Select(part => $"{part.Length}:{part}"));
            // Preserve versions issued before the migration until the first write.
            if (Revision != 0) text += ":" + Revision.ToString(CultureInfo.InvariantCulture);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

            // A database column fills up the decimals: 100 and 100.0000 are the same.
            static string ToText(decimal number) => number.ToString("G29", CultureInfo.InvariantCulture);
        }
    }

    public BondDetails()
    {
    }

    [SetsRequiredMembers]
    [JsonConstructor]
    public BondDetails(string name, string issuer, DateOnly startEmissionDate, DateOnly endEmissionDate,
        List<BondCalculationMethod> calculationMethods, Currency? currency = null, BondType type = BondType.InflationBond,
        decimal unitValue = 100m)
    {
        Name = name;
        Issuer = issuer;
        StartEmissionDate = startEmissionDate;
        EndEmissionDate = endEmissionDate;
        Type = type;
        Currency = currency ?? DefaultCurrency.PLN;
        UnitValue = unitValue;

        var methodsWithBackRefs = calculationMethods
            .Select(m => m with { BondDetails = this })
            .ToList();

        CalculationMethods.Clear();
        CalculationMethods.AddRange(methodsWithBackRefs);
    }

}