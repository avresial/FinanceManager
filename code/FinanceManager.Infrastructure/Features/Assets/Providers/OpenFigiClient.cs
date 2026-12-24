using FinanceManager.Application.Assets.Resolution;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FinanceManager.Infrastructure.Features.Assets.Providers;

/// <summary>
/// OpenFIGI API client for resolving ticker symbols to FIGI identifiers and listing metadata.
/// OpenFIGI returns figi/compositeFigi/shareClassFigi (never ISIN) for a ticker mapping.
/// See: https://www.openfigi.com/api
/// </summary>
internal sealed class OpenFigiClient(
    HttpClient httpClient,
    ILogger<OpenFigiClient> logger,
    IExternalServiceConfigService configService) : IOpenFigiClient
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<IReadOnlyList<OpenFigiListing>> MapByTickerAsync(string baseTicker, string? exchCode = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(baseTicker))
            return [];

        var request = new OpenFigiMappingRequest
        {
            IdType = "TICKER",
            IdValue = baseTicker,
            ExchCode = string.IsNullOrWhiteSpace(exchCode) ? null : exchCode
        };

        return await ExecuteMapping([request], $"ticker {Sanitize(baseTicker)} / exchCode {Sanitize(exchCode) ?? "(any)"}", knownIsin: null, ct);
    }

    public async Task<IReadOnlyList<OpenFigiListing>> MapByIsinAsync(string isin, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(isin))
            return [];

        var request = new OpenFigiMappingRequest
        {
            IdType = "ID_ISIN",
            IdValue = isin
        };

        // OpenFIGI never echoes ISIN in its response, so stamp the queried ISIN back onto the
        // results to preserve it as a cross-reference on the ID_ISIN input path.
        return await ExecuteMapping([request], $"ISIN {Sanitize(isin)}", knownIsin: isin, ct);
    }

    public async Task<IReadOnlyList<OpenFigiListing>> MapByShareClassFigiAsync(string shareClassFigi, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(shareClassFigi))
            return [];

        var request = new OpenFigiMappingRequest
        {
            IdType = "ID_BB_GLOBAL_SHARE_CLASS_LEVEL",
            IdValue = shareClassFigi
        };

        return await ExecuteMapping([request], $"share class FIGI {Sanitize(shareClassFigi)}", knownIsin: null, ct);
    }

    private async Task<IReadOnlyList<OpenFigiListing>> ExecuteMapping(List<OpenFigiMappingRequest> requests, string debugLabel, string? knownIsin, CancellationToken ct)
    {
        var serviceConfig = await configService.GetServiceAsync("OpenFigi", ct);
        if (!serviceConfig.IsEnabled)
        {
            logger.LogDebug("OpenFIGI is disabled; skipping mapping for {DebugLabel}", debugLabel);
            return [];
        }

        var url = $"{serviceConfig.BaseUrl.TrimEnd('/')}/mapping";

        var content = JsonSerializer.Serialize(requests);
        using var httpContent = new StringContent(content, System.Text.Encoding.UTF8, "application/json");

        if (!string.IsNullOrWhiteSpace(serviceConfig.ApiKey))
            httpContent.Headers.Add("X-OPENFIGI-APIKEY", serviceConfig.ApiKey);

        using var response = await httpClient.PostAsync(url, httpContent, ct);
        if (!response.IsSuccessStatusCode)
        {
            // Surface transport-level failures (rate limits, outages) so callers can back off /
            // enter cooldown. Distinct from a successful response that simply contains no listings.
            logger.LogWarning("OpenFIGI mapping request failed with status {StatusCode} for {DebugLabel}", response.StatusCode, debugLabel);
            throw new HttpRequestException($"OpenFIGI mapping request failed with status {response.StatusCode}");
        }

        var responseContent = await response.Content.ReadAsStringAsync(ct);

        List<OpenFigiMappingResponse>? jobs;
        try
        {
            jobs = JsonSerializer.Deserialize<List<OpenFigiMappingResponse>>(responseContent, _jsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "OpenFIGI returned unparseable content for {DebugLabel}", debugLabel);
            return [];
        }

        if (jobs is null || jobs.Count == 0)
        {
            logger.LogDebug("OpenFIGI returned no results for {DebugLabel}", debugLabel);
            return [];
        }

        // OpenFIGI v3 wraps each job's matches inside a "data" array; flatten across all jobs.
        var listings = new List<OpenFigiListing>();
        foreach (var job in jobs)
        {
            if (job.Data is null)
                continue;

            foreach (var match in job.Data)
            {
                // OpenFIGI is a FIGI service: its mapping response carries figi/compositeFigi/
                // shareClassFigi but never an "isin" field. ShareClassFigi is the canonical identity.
                // ISIN only exists here when we supplied it as input (knownIsin).
                listings.Add(new OpenFigiListing(
                    Isin: knownIsin,
                    Ticker: match.Ticker ?? string.Empty,
                    Name: match.Name ?? string.Empty,
                    ExchCode: match.ExchCode ?? string.Empty,
                    Figi: match.Figi,
                    CompositeFigi: match.CompositeFigi,
                    ShareClassFigi: match.ShareClassFigi,
                    SecurityType: match.SecurityType,
                    SecurityType2: match.SecurityType2,
                    MarketSector: match.MarketSector));
            }
        }

        if (listings.Count == 0)
            logger.LogDebug("OpenFIGI returned no listings for {DebugLabel}", debugLabel);

        return listings;
    }

    // Strip CR/LF so attacker-influenced ticker/ISIN values cannot forge log entries (log injection).
    private static string? Sanitize(string? value)
        => value?.Replace("\r", string.Empty).Replace("\n", string.Empty);

    private sealed class OpenFigiMappingRequest
    {
        [JsonPropertyName("idType")]
        public string IdType { get; set; } = string.Empty;

        [JsonPropertyName("idValue")]
        public string IdValue { get; set; } = string.Empty;

        // OpenFIGI rejects an empty exchCode ("exchCode must be a valid string"), so omit it when unfiltered.
        [JsonPropertyName("exchCode")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ExchCode { get; set; }
    }

    private sealed class OpenFigiMappingResponse
    {
        [JsonPropertyName("data")]
        public List<OpenFigiMatch>? Data { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }
    }

    private sealed class OpenFigiMatch
    {
        [JsonPropertyName("figi")]
        public string? Figi { get; set; }

        [JsonPropertyName("ticker")]
        public string? Ticker { get; set; }

        [JsonPropertyName("compositeFigi")]
        public string? CompositeFigi { get; set; }

        [JsonPropertyName("shareClassFigi")]
        public string? ShareClassFigi { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("exchCode")]
        public string? ExchCode { get; set; }

        [JsonPropertyName("securityType")]
        public string? SecurityType { get; set; }

        [JsonPropertyName("securityType2")]
        public string? SecurityType2 { get; set; }

        [JsonPropertyName("marketSector")]
        public string? MarketSector { get; set; }
    }
}