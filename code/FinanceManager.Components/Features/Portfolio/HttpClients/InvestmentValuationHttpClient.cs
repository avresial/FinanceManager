using FinanceManager.Contracts.Portfolio;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using System.Globalization;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Portfolio.HttpClients;

public class InvestmentValuationHttpClient(HttpClient httpClient)
{
    public async Task<PortfolioPricesDto> GetHoldingPricesAsync(int currencyId, DateTime date) =>
        await httpClient.GetFromJsonAsync<PortfolioPricesDto>(
            $"{httpClient.BaseAddress}api/InvestmentValuation/HoldingPrices/{currencyId}/{date:yyyy-MM-dd}")
            ?? throw new InvalidOperationException("Missing portfolio prices.");

    /// <summary>
    /// Per-transaction valuations of the caller's Buy trades among <paramref name="transactionIds"/> (linked to an account or not), in
    /// server order; the server accepts up to 200 ids per request. An empty list means nothing could
    /// be priced: a failed request throws instead, so the snapshot-backed details page can tell the
    /// two apart and keep the valuations it already painted. See docs/architecture/concepts/ui-snapshots.md.
    /// </summary>
    public async Task<IReadOnlyList<InvestmentTransactionValuationDto>> GetTransactionValuationsAsync(
        int currencyId,
        IReadOnlyCollection<long> transactionIds,
        CancellationToken cancellationToken = default)
    {
        if (transactionIds.Count == 0) return [];

        var query = "?" + string.Join("&", transactionIds.Select(id => $"transactionIds={id}"));
        using var response = await httpClient.GetAsync(
            $"{httpClient.BaseAddress}api/InvestmentValuation/TransactionValuations/{currencyId}{query}",
            cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<IReadOnlyList<InvestmentTransactionValuationDto>>(cancellationToken) ?? [];
    }

    public Task<IReadOnlyDictionary<DateTime, decimal>> GetValueSeriesAsync(int currencyId, DateTime start, DateTime end, bool requireSuccess = false) =>
        ReadSeriesAsync($"api/InvestmentValuation/ValueSeries/{currencyId}/{Iso(start)}/{Iso(end)}", requireSuccess);

    public Task<IReadOnlyDictionary<DateTime, decimal>> GetCapitalSeriesAsync(int currencyId, DateTime start, DateTime end) =>
        ReadSeriesAsync($"api/InvestmentValuation/CapitalSeries/{currencyId}/{Iso(start)}/{Iso(end)}", requireSuccess: true);

    /// <summary>A failed request throws, so it is never mistaken for a benchmark that cannot be calculated.</summary>
    public async Task<InvestmentBenchmarkSeries> GetBenchmarkSeriesAsync(int currencyId, DateTime start, DateTime end, long? listingId)
    {
        var url = $"{httpClient.BaseAddress}api/InvestmentValuation/BenchmarkSeries/"
            + $"{currencyId}/{Iso(start)}/{Iso(end)}";
        if (listingId is long id)
            url += $"?listingId={id}";

        return await httpClient.GetFromJsonAsync<InvestmentBenchmarkSeries>(url) ?? InvestmentBenchmarkSeries.Empty;
    }

    private async Task<IReadOnlyDictionary<DateTime, decimal>> ReadSeriesAsync(string url, bool requireSuccess)
    {
        using var response = await httpClient.GetAsync(url);
        if (!response.IsSuccessStatusCode && !requireSuccess) return new Dictionary<DateTime, decimal>();
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Dictionary<DateTime, decimal>>() ?? [];
    }

    // Date-only ISO form so the value binds cleanly to the route's DateTime constraint.
    private static string Iso(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}