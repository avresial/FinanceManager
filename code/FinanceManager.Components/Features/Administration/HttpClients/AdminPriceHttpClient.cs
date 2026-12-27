using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Domain.Assets.Dtos;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Administration.HttpClients;

/// <summary>Typed client for the monthly admin price report and its background fetch actions.</summary>
public sealed class AdminPriceHttpClient(HttpClient httpClient)
{
    private string Base => $"{httpClient.BaseAddress}api/admin/assets";

    public async Task<MissingPriceMonth> GetMonth(DateOnly month, CancellationToken ct = default) =>
        await httpClient.GetFromJsonAsync<MissingPriceMonth>($"{Base}/prices/missing/{month.ToString("yyyy-MM", CultureInfo.InvariantCulture)}", ct)
        ?? throw new InvalidOperationException("The missing price response was empty.");

    public async Task<IReadOnlyList<MissingPriceProviderMetadata>> GetProviders(CancellationToken ct = default) =>
        await httpClient.GetFromJsonAsync<IReadOnlyList<MissingPriceProviderMetadata>>($"{Base}/prices/providers", ct)
        ?? throw new InvalidOperationException("The price provider response was empty.");

    public async Task SaveDecisions(DateOnly month, MissingPriceDecisions decisions, CancellationToken ct = default)
    {
        using var response = await httpClient.PutAsJsonAsync(MissingPricesUrl(month) + "/decisions", decisions, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<AdminMissingPriceFetchStatus?> GetFetchStatus(CancellationToken ct = default)
    {
        using var response = await httpClient.GetAsync($"{Base}/prices/missing-fetch", ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AdminMissingPriceFetchStatus>(cancellationToken: ct)
            ?? throw new InvalidOperationException("The missing price fetch response was empty.");
    }

    public Task<AdminMissingPriceFetchStatus> StartFetch(AdminMissingPriceFetchRequest request, CancellationToken ct = default) =>
        PostFetch($"{Base}/prices/missing-fetch", request, ct);

    public async Task<AdminMissingPriceFetchStatus> StopFetch(Guid id, CancellationToken ct = default)
    {
        using var response = await httpClient.DeleteAsync($"{Base}/prices/missing-fetch/{id}", ct);
        return await ReadFetchStatus(response, ct);
    }

    public async Task<bool> RemoveManualPrice(long listingId, DateOnly day, CancellationToken ct = default)
    {
        using var response = await httpClient.DeleteAsync(
            $"{Base}/listings/{listingId}/prices/manual/{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return false;
        response.EnsureSuccessStatusCode();
        return true;
    }

    private async Task<AdminMissingPriceFetchStatus> PostFetch(string url, AdminMissingPriceFetchRequest request, CancellationToken ct)
    {
        using var response = await httpClient.PostAsJsonAsync(url, request, ct);
        return await ReadFetchStatus(response, ct);
    }

    private static async Task<AdminMissingPriceFetchStatus> ReadFetchStatus(HttpResponseMessage response, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AdminMissingPriceFetchStatus>(cancellationToken: ct)
            ?? throw new InvalidOperationException("The missing price fetch response was empty.");
    }

    private string MissingPricesUrl(DateOnly month) =>
        $"{Base}/prices/missing/{month.ToString("yyyy-MM", CultureInfo.InvariantCulture)}";
}