namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>A short reason why the source could not be asked for some days, and how many days it concerns.</summary>
public sealed record MissingPriceFetchProblem(string Reason, int Days);