namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>Rows without a problem are saved even when others are refused.</summary>
public record ManualPricesResult(int Saved, IReadOnlyList<RefusedManualPrice> Refused);