namespace FinanceManager.Contracts.Portfolio;

public sealed record PortfolioPricesDto(string Currency, IReadOnlyList<HoldingPricesDto> Holdings, int Omitted);