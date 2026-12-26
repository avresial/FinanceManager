namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>Many manual prices to save in one request.</summary>
public record ManualPricesRequest(IReadOnlyList<ManualPriceRow> Prices)
{
    public const int MaxRows = 10_000;
}