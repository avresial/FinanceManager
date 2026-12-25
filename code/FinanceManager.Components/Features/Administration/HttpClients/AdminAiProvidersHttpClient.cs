using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Administration.HttpClients;

public class AdminAiProvidersHttpClient(HttpClient httpClient)
{
    public async Task<AiConfigurationResponse?> GetConfigurationAsync(CancellationToken ct = default) =>
        await httpClient.GetFromJsonAsync<AiConfigurationResponse>(
            $"{httpClient.BaseAddress}api/admin/ai-providers", ct);

    public async Task UpdateProviderAsync(string providerName, UpdateProviderRequest request, CancellationToken ct = default)
    {
        using var response = await httpClient.PutAsJsonAsync(
            $"{httpClient.BaseAddress}api/admin/ai-providers/{Uri.EscapeDataString(providerName)}", request, ct);
        await EnsureSavedAsync(response, ct);
    }

    public async Task AddModelAsync(string providerName, AddModelRequest request, CancellationToken ct = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            $"{httpClient.BaseAddress}api/admin/ai-providers/{Uri.EscapeDataString(providerName)}/models", request, ct);
        await EnsureSavedAsync(response, ct);
    }

    public async Task UpdateModelAsync(string providerName, int modelId, UpdateModelRequest request, CancellationToken ct = default)
    {
        using var response = await httpClient.PutAsJsonAsync(
            $"{httpClient.BaseAddress}api/admin/ai-providers/{Uri.EscapeDataString(providerName)}/models/{modelId}", request, ct);
        await EnsureSavedAsync(response, ct);
    }

    public async Task DeleteModelAsync(string providerName, int modelId, CancellationToken ct = default)
    {
        using var response = await httpClient.DeleteAsync(
            $"{httpClient.BaseAddress}api/admin/ai-providers/{Uri.EscapeDataString(providerName)}/models/{modelId}", ct);
        await EnsureSavedAsync(response, ct);
    }

    public async Task UpdateFallbackAsync(UpdateFallbackRequest request, CancellationToken ct = default)
    {
        using var response = await httpClient.PutAsJsonAsync(
            $"{httpClient.BaseAddress}api/admin/ai-providers/fallback", request, ct);
        await EnsureSavedAsync(response, ct);
    }

    private static async Task EnsureSavedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.Content.Headers.ContentType?.MediaType == "text/plain")
        {
            var reason = (await response.Content.ReadAsStringAsync(ct)).Trim();
            if (reason.Length > 0) throw new AiProviderRequestRejectedException(reason);
        }
        response.EnsureSuccessStatusCode();
    }
}