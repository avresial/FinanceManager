namespace FinanceManager.Components.Features.Labels.Models;

/// <summary>Names the currencies a total leaves out because they have no exchange rate.</summary>
public static class UnconvertedCurrencies
{
    /// <summary>The codes other than <paramref name="totalCurrency"/>, as shown to the user ("EUR, USD"); empty without any.</summary>
    public static string Describe(IEnumerable<string> currencies, string totalCurrency) =>
        string.Join(", ", currencies.Where(x => x != totalCurrency).Distinct().Order(StringComparer.Ordinal));
}
