using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Components.Features.Administration.HttpClients;

/// <summary>
/// Typed client for the admin asset-management API (assets, listings, provider symbols).
/// </summary>
public class AssetHttpClient(HttpClient httpClient, ILogger<AssetHttpClient> logger)
{
    private string Base => $"{httpClient.BaseAddress}api/admin/assets";

    public async Task<IncompleteAssetPage> GetIncomplete(int page, string? search, CancellationToken ct = default) =>
        await httpClient.GetFromJsonAsync<IncompleteAssetPage>($"{Base}/incomplete?page={page}&pageSize=20&search={Uri.EscapeDataString(search ?? string.Empty)}", ct)
        ?? throw new InvalidOperationException("The incomplete assets response was empty.");

    public async Task<MarketDataSymbolDto> ValidateQueueSymbol(long listingId, MarketDataSymbolDto symbol, CancellationToken ct = default, long? replaceSymbolId = null)
    {
        var path = $"{Base}/incomplete/listings/{listingId}/symbols";
        if (replaceSymbolId is long id)
            path += $"?replaceSymbolId={id}";
        using var response = await httpClient.PostAsJsonAsync(path, symbol, ct);
        await EnsureWriteAccepted(response, ct);
        return await response.Content.ReadFromJsonAsync<MarketDataSymbolDto>(cancellationToken: ct)
            ?? throw new InvalidOperationException("The symbol response was empty.");
    }

    public async Task<List<InstrumentDiscoveryResultDto>> SearchExternal(string query, CancellationToken ct = default) =>
        await httpClient.GetFromJsonAsync<List<InstrumentDiscoveryResultDto>>($"{Base}/discovery/search?query={Uri.EscapeDataString(query)}", ct) ?? [];

    public Task<AdminAssetDraftDto> GetExternalDraft(InstrumentDiscoveryResultDto instrument, CancellationToken ct = default) =>
        PostDiscovery<InstrumentDiscoveryResultDto, AdminAssetDraftDto>("draft", instrument, ct);

    public Task<List<InstrumentDiscoveryResultDto>> FindExternalListings(AssetDto asset, CancellationToken ct = default) =>
        PostDiscovery<AssetDto, List<InstrumentDiscoveryResultDto>>("listings", asset, ct);

    public Task<List<MarketDataSymbolResolution>> FindExternalSymbols(InstrumentDiscoveryResultDto instrument, long? listingId = null, CancellationToken ct = default) =>
        PostDiscovery<InstrumentDiscoveryResultDto, List<MarketDataSymbolResolution>>($"symbols{(listingId is > 0 ? $"?listingId={listingId}" : string.Empty)}", instrument, ct);

    public Task<AssetDto> CreateExternalAsset(AssetDto asset, CancellationToken ct = default) =>
        PostDiscovery<AssetDto, AssetDto>("create", asset, ct);

    private async Task<TResponse> PostDiscovery<TRequest, TResponse>(string path, TRequest request, CancellationToken ct)
    {
        using var response = await httpClient.PostAsJsonAsync($"{Base}/discovery/{path}", request, ct);
        await EnsureWriteAccepted(response, ct);
        return await response.Content.ReadFromJsonAsync<TResponse>(cancellationToken: ct)
            ?? throw new InvalidOperationException("The external discovery response was empty.");
    }

    public async Task<List<AssetDto>> GetAssets(CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<AssetDto>>(Base, cancellationToken)
        ?? throw new InvalidOperationException("The assets response was empty.");

    public async Task<AssetDto?> GetAsset(long id, CancellationToken cancellationToken = default)
    {
        try
        {
            return await httpClient.GetFromJsonAsync<AssetDto>($"{Base}/{id}", cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error fetching asset {Id}: {Message}", id, ex.Message);
            return null;
        }
    }

    public async Task<AssetDto?> ReadAsset(long id, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"{Base}/{id}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AssetDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The asset response was empty.");
    }

    public Task UpdateAsset(long id, AssetDto asset, CancellationToken ct = default) =>
        WriteAsync(httpClient.PutAsJsonAsync($"{Base}/{id}", asset, ct), ct);

    /// <param name="onlyEmpty">The server refuses the delete when the asset has listings.</param>
    public Task DeleteAsset(long id, CancellationToken ct = default, bool onlyEmpty = false) =>
        WriteAsync(httpClient.DeleteAsync($"{Base}/{id}{(onlyEmpty ? "?onlyEmpty=true" : null)}", ct), ct);

    public Task CreateListing(long assetId, AssetListingDto listing, CancellationToken ct = default) =>
        WriteAsync(httpClient.PostAsJsonAsync($"{Base}/discovery/{assetId}/listings", listing, ct), ct);

    public Task UpdateListing(long id, AssetListingDto listing, CancellationToken ct = default) =>
        WriteAsync(httpClient.PutAsJsonAsync($"{Base}/listings/{id}", listing, ct), ct);

    public Task DeleteListing(long id, CancellationToken ct = default) =>
        WriteAsync(httpClient.DeleteAsync($"{Base}/listings/{id}", ct), ct);

    public Task CreateSymbol(long listingId, MarketDataSymbolDto symbol, CancellationToken ct = default) =>
        WriteAsync(httpClient.PostAsJsonAsync($"{Base}/listings/{listingId}/symbols", symbol, ct), ct);

    public Task UpdateSymbol(long id, MarketDataSymbolDto symbol, CancellationToken ct = default) =>
        WriteAsync(httpClient.PutAsJsonAsync($"{Base}/symbols/{id}", symbol, ct), ct);

    public Task DeleteSymbol(long id, CancellationToken ct = default) =>
        WriteAsync(httpClient.DeleteAsync($"{Base}/symbols/{id}", ct), ct);

    private static async Task WriteAsync(Task<HttpResponseMessage> pending, CancellationToken ct)
    {
        using var response = await pending;
        await EnsureWriteAccepted(response, ct);
    }

    private static async Task EnsureWriteAccepted(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var reason = problem.TryGetProperty("reason", out var value) ? value.GetString() : null;
            throw new AssetRequestRejectedException(reason switch
            {
                "transactions" => "Deletion blocked by investment transactions.",
                "dividends" => "Deletion blocked by dividend payments.",
                "saved-prices" => "Deletion blocked by saved prices.",
                "concurrent-change" => "Another change was made at the same moment. Reload the asset and try again.",
                "fetch-running" => "Missing prices are already being fetched. Wait for that run or stop it.",
                "listings" => "It has listings now. To delete them too, use Delete asset on its card.",
                "last-listing" => "An asset must keep at least one listing.",
                _ => "The change conflicts with the current catalog. Reload the asset and try again."
            }, reason);
        }
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var message = await response.Content.ReadAsStringAsync(ct);
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
                message = JsonSerializer.Deserialize<JsonElement>(message) is { ValueKind: JsonValueKind.String } element
                    ? element.GetString() ?? "" : "";
            else if (response.Content.Headers.ContentType?.MediaType != "text/plain")
                message = "";
            throw new AssetRequestRejectedException(string.IsNullOrWhiteSpace(message) ? "Check the entered values and try again." : message);
        }
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new AssetRequestRejectedException("This item no longer exists. Reload the asset.", "not-found");
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<MissingPriceProviderMetadata>> GetMissingPriceProviders(CancellationToken ct = default) =>
        await httpClient.GetFromJsonAsync<IReadOnlyList<MissingPriceProviderMetadata>>($"{Base}/prices/providers", ct)
        ?? throw new InvalidOperationException("The price provider response was empty.");

    public async Task<ManualPricesResult> AddManualPrices(ManualPricesRequest request, CancellationToken ct = default)
    {
        using var response = await httpClient.PostAsJsonAsync($"{Base}/prices/manual", request, ct);
        await EnsureWriteAccepted(response, ct);
        return await response.Content.ReadFromJsonAsync<ManualPricesResult>(cancellationToken: ct)
            ?? throw new InvalidOperationException("The manual prices response was empty.");
    }

    public async Task<bool> RemoveManualPrice(long listingId, DateOnly day, CancellationToken ct = default)
    {
        using var response = await httpClient.DeleteAsync(
            FormattableString.Invariant($"{Base}/listings/{listingId}/prices/manual/{day:yyyy-MM-dd}"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return false;
        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<MissingPriceMonth> GetMissingPrices(DateOnly month, CancellationToken ct = default) =>
        await httpClient.GetFromJsonAsync<MissingPriceMonth>(MissingPricesUrl(month), ct)
        ?? throw new InvalidOperationException("The missing price response was empty.");

    public Task SaveMissingPriceDecisions(DateOnly month, MissingPriceDecisions decisions, CancellationToken ct = default) =>
        WriteAsync(httpClient.PutAsJsonAsync($"{MissingPricesUrl(month)}/decisions", decisions, ct), ct);

    public async Task<MissingPriceFetchStatus> StartMissingPriceFetch(MissingPriceFetchRequest request, CancellationToken ct = default)
    {
        using var response = await httpClient.PostAsJsonAsync($"{Base}/prices/missing-fetch", request, ct);
        return await ReadFetchStatus(response, ct);
    }

    /// <summary>The running or last finished run, or null when none was started since the server started.</summary>
    public async Task<MissingPriceFetchStatus?> GetMissingPriceFetch(CancellationToken ct = default)
    {
        using var response = await httpClient.GetAsync($"{Base}/prices/missing-fetch", ct);
        return response.StatusCode == HttpStatusCode.NoContent ? null : await ReadFetchStatus(response, ct);
    }

    /// <summary>Stops the run and returns its last status. Prices saved so far stay.</summary>
    public async Task<MissingPriceFetchStatus> StopMissingPriceFetch(Guid id, CancellationToken ct = default)
    {
        using var response = await httpClient.DeleteAsync($"{Base}/prices/missing-fetch/{id}", ct);
        return await ReadFetchStatus(response, ct);
    }

    private static async Task<MissingPriceFetchStatus> ReadFetchStatus(HttpResponseMessage response, CancellationToken ct)
    {
        await EnsureWriteAccepted(response, ct);
        return await response.Content.ReadFromJsonAsync<MissingPriceFetchStatus>(cancellationToken: ct)
            ?? throw new InvalidOperationException("The missing price fetch response was empty.");
    }

    private string MissingPricesUrl(DateOnly month) =>
        FormattableString.Invariant($"{Base}/prices/missing/{month:yyyy-MM}");

    public async Task<bool> AddManualPrice(long listingId, ManualPriceRequest request, CancellationToken cancellationToken = default) =>
        (await httpClient.PostAsJsonAsync($"{Base}/listings/{listingId}/prices/manual", request, cancellationToken)).IsSuccessStatusCode;
}