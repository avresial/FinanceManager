using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FinanceManager.Infrastructure.Features.Assets.Providers;

internal sealed class AlphaVantageClient(
    HttpClient httpClient,
    ILogger<AlphaVantageClient> logger,
    IExternalServiceConfigService configService,
    AlphaVantageRequestBudget budget) : IAlphaVantageClient, IStockPriceSource
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public string Name => "AlphaVantage";
    public MarketDataProvider? Provider => MarketDataProvider.AlphaVantage;
    public int Priority => 100;

    public async Task<IReadOnlyList<TickerSearchMatch>?> SearchTicker(string keywords, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(keywords)) return [];

        var config = await configService.GetServiceAsync("AlphaVantage", ct);
        var apiKey = config.ApiKey;
        if (!config.IsEnabled || string.IsNullOrWhiteSpace(apiKey))
        {
            logger.LogWarning("Alpha Vantage is disabled or unconfigured.");
            return [];
        }

        if (!budget.TryConsume())
        {
            logger.LogWarning("Alpha Vantage's request budget is exhausted.");
            return null;
        }

        var url = BuildUrl($"function=SYMBOL_SEARCH&keywords={Uri.EscapeDataString(keywords)}&apikey={apiKey}", config.BaseUrl);

        try
        {
            using var response = await httpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Stock API search failed with status {StatusCode}", response.StatusCode);
                return null;
            }

            var content = await response.Content.ReadAsStringAsync(ct);
            var apiResponse = JsonSerializer.Deserialize<AlphaVantageSymbolSearchResponse>(content, _jsonOptions);
            if (apiResponse?.BestMatches is null) return null;

            var result = new List<TickerSearchMatch>(apiResponse.BestMatches.Count);
            foreach (var match in apiResponse.BestMatches)
            {
                result.Add(new TickerSearchMatch
                {
                    Symbol = match.Symbol ?? string.Empty,
                    Name = match.Name ?? string.Empty,
                    Type = match.Type ?? string.Empty,
                    Region = match.Region ?? string.Empty,
                    MarketOpen = match.MarketOpen ?? string.Empty,
                    MarketClose = match.MarketClose ?? string.Empty,
                    Timezone = match.Timezone ?? string.Empty,
                    Currency = match.Currency ?? string.Empty,
                    MatchScore = ParseDecimal(match.MatchScore)
                });
            }

            return result;
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Stock API search cancelled for the requested keywords.");
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Stock API search cancelled or timed out.");
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Stock API search failed for keywords {Keywords}", keywords);
            return null;
        }
    }

    public async Task<IReadOnlyList<StockPrice>> GetDailySeries(string ticker, DateTime start, DateTime end, Currency currency, CancellationToken ct = default)
    {
        return await GetDailySeries(ticker, string.Empty, start, end, currency, ct);
    }

    public async Task<IReadOnlyList<StockPrice>> GetDailySeries(string ticker, string isin, DateTime start, DateTime end, Currency currency, CancellationToken ct = default) =>
        (await ReadDailySeries(MarketDataProvider.AlphaVantage, ticker, isin, start, end, currency, ct)).Prices;

    public async Task<StockPriceSeries> ReadDailySeries(MarketDataProvider provider, string ticker, string isin, DateTime start, DateTime end, Currency currency, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ticker)) return StockPriceSeries.Rejected;

        var config = await configService.GetServiceAsync("AlphaVantage", ct);
        var apiKey = config.ApiKey;
        if (!config.IsEnabled || string.IsNullOrWhiteSpace(apiKey))
        {
            logger.LogWarning("Alpha Vantage is disabled or unconfigured.");
            return StockPriceSeries.Unavailable;
        }

        if (!budget.TryConsume())
        {
            logger.LogWarning("The Alpha Vantage request budget of today is exhausted.");
            return StockPriceSeries.RateLimited(null);
        }

        try
        {
            var url = BuildUrl($"function=TIME_SERIES_DAILY&symbol={Uri.EscapeDataString(ticker)}&outputsize=compact&apikey={apiKey}", config.BaseUrl);
            using var response = await httpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Stock API daily series failed with status {StatusCode}", response.StatusCode);
                return StockPriceSeries.FromHttpError(response.StatusCode);
            }

            var answer = JsonSerializer.Deserialize<AlphaVantageDailyResponse>(await response.Content.ReadAsStringAsync(ct), _jsonOptions);
            if (answer?.Series is null or { Count: 0 })
                return ExplainEmptyAnswer(answer, ticker, apiKey);

            var prices = new List<StockPrice>();
            foreach (var entry in answer.Series)
            {
                if (!TryParseDate(entry.Key, out var date)) continue;
                if (date < start.Date || date > end.Date) continue;

                var close = ParseDecimal(entry.Value?.Close);
                if (close <= 0) continue;

                prices.Add(new StockPrice
                {
                    Isin = isin,
                    PricePerUnit = close,
                    Currency = currency,
                    Date = date
                });
            }

            if (prices.Count == 0)
                logger.LogWarning("Stock API returned {Count} daily prices for {Ticker}, but none between {Start} and {End}.",
                    answer.Series.Count, Sanitize(ticker), start.Date, end.Date);

            return StockPriceSeries.Ok(prices);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Stock API daily series cancelled.");
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Stock API daily series cancelled or timed out.");
            return StockPriceSeries.Failed;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Stock API daily series failed for ticker {Ticker}", Sanitize(ticker));
            return StockPriceSeries.Failed;
        }
    }

    // Alpha Vantage reports limits and unknown symbols as a text in a successful answer.
    private StockPriceSeries ExplainEmptyAnswer(AlphaVantageDailyResponse? answer, string ticker, string apiKey)
    {
        // The text about a used-up limit repeats the key.
        var reason = (answer?.Information ?? answer?.Note ?? answer?.ErrorMessage ?? "empty response")
            .Replace(apiKey, "***", StringComparison.OrdinalIgnoreCase);
        logger.LogWarning("Stock API returned no daily prices for {Ticker} ({Reason}).", Sanitize(ticker), Sanitize(reason));

        if (Mentions("1 request per second")) return StockPriceSeries.RateLimited(TimeSpan.FromSeconds(2), keepPace: true);
        if (Mentions("rate limit") || Mentions("per day") || Mentions("per minute")) return StockPriceSeries.RateLimited(null);
        if (Mentions("apikey") && Mentions("invalid")) return StockPriceSeries.Unavailable;
        return answer?.ErrorMessage is null && answer?.Information is null ? StockPriceSeries.Ok([]) : StockPriceSeries.Rejected;

        bool Mentions(string text) => reason.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    // Strip CR/LF so a stored symbol or an answer cannot forge log entries (log injection).
    private static string Sanitize(string value) => value.Replace("\r", string.Empty).Replace("\n", string.Empty);

    private static string BuildUrl(string query, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return query;

        if (baseUrl.Contains('?'))
            return $"{baseUrl}&{query}";

        return $"{baseUrl}?{query}";
    }

    private static bool TryParseDate(string value, out DateTime date)
    {
        var ok = DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed);
        date = DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
        return ok;
    }

    private static decimal ParseDecimal(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0m;
        return decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;
    }

    private sealed class AlphaVantageSymbolSearchResponse
    {
        [JsonPropertyName("bestMatches")]
        public List<AlphaVantageSymbolSearchMatch>? BestMatches { get; set; }
    }

    private sealed class AlphaVantageSymbolSearchMatch
    {
        [JsonPropertyName("1. symbol")]
        public string? Symbol { get; set; }

        [JsonPropertyName("2. name")]
        public string? Name { get; set; }

        [JsonPropertyName("3. type")]
        public string? Type { get; set; }

        [JsonPropertyName("4. region")]
        public string? Region { get; set; }

        [JsonPropertyName("5. marketOpen")]
        public string? MarketOpen { get; set; }

        [JsonPropertyName("6. marketClose")]
        public string? MarketClose { get; set; }

        [JsonPropertyName("7. timezone")]
        public string? Timezone { get; set; }

        [JsonPropertyName("8. currency")]
        public string? Currency { get; set; }

        [JsonPropertyName("9. matchScore")]
        public string? MatchScore { get; set; }
    }

    private sealed class AlphaVantageDailyResponse
    {
        public string? Information { get; set; }
        public string? Note { get; set; }

        [JsonPropertyName("Error Message")]
        public string? ErrorMessage { get; set; }

        [JsonPropertyName("Time Series (Daily)")]
        public Dictionary<string, AlphaVantageDailySeriesEntry>? Series { get; set; }
    }

    private sealed class AlphaVantageDailySeriesEntry
    {
        [JsonPropertyName("4. close")]
        public string? Close { get; set; }

    }
}