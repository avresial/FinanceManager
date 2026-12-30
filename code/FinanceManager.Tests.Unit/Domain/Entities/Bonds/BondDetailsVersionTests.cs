using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Domain.Entities.Bonds;

[Trait("Category", "Unit")]
public class BondDetailsVersionTests
{
    [Fact]
    public void SameContent_HasTheSameVersion_HoweverItIsStoredOrSent()
    {
        var bond = Create();
        var stored = Create();
        bond.Revision = stored.Revision = 2;
        // A database fills up the decimals and gives the rates in any order.
        stored.UnitValue = 100.0000m;
        stored.CalculationMethods[0].Rate = 0.010000m;
        stored.CalculationMethods.Reverse();
        var sent = JsonSerializer.Deserialize<BondDetails>(JsonSerializer.Serialize(stored, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;

        Assert.Equal(bond.Version, stored.Version);
        Assert.Equal(bond.Version, sent.Version);
    }

    [Fact]
    public void EveryChange_GivesAnotherVersion()
    {
        Action<BondDetails>[] changes =
        [
            _ => { },
            bond => bond.Revision++,
            bond => bond.Id = 8,
            bond => bond.Name = "Larch 39",
            bond => bond.Issuer = "Elm Works",
            bond => (bond.Name, bond.Issuer) = ("Larch 38A", "lder Basin"),
            bond => bond.StartEmissionDate = new(2025, 1, 2),
            bond => bond.EndEmissionDate = new(2025, 2, 1),
            bond => bond.Currency = new Currency { Id = 2, ShortName = "EUR", Symbol = "€" },
            bond => bond.UnitValue = 100.01m,
            bond => bond.CalculationMethods[0].Rate = 0.02m,
            bond => bond.CalculationMethods[0].DateValue = "2026-12-30",
            bond => bond.CalculationMethods[0] = bond.CalculationMethods[0] with { Id = 3 },
            bond => bond.CalculationMethods.RemoveAt(1),
        ];

        var versions = changes.Select(change =>
        {
            var bond = Create();
            change(bond);
            return bond.Version;
        });
        Assert.Equal(changes.Length, versions.Distinct().Count());
    }

    private static BondDetails Create() => new("Larch 38", "Alder Basin", new(2025, 1, 1), new(2025, 1, 31),
        [new() { Id = 1, DateValue = "2026-12-31", Rate = 0.01m }, new() { Id = 2, DateValue = "2027-12-31", Rate = 0.02m }])
    { Id = 7 };
}