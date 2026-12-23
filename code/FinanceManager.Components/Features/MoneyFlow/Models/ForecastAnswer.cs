namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>Whether the cash lasts, in two sentences: what happens, and the lowest balance with the income that ends it.</summary>
public sealed record ForecastAnswer(string Headline, string Detail, bool IsBelowZero);