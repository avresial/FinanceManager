using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Labels.HttpClients;

/// <summary>
/// <see cref="Add"/>, <see cref="UpdateName"/> and <see cref="Delete"/> throw <see cref="InvalidOperationException"/> with the
/// server's reason when it refuses the change, and return <c>false</c> on any other failure. A change that names the value it
/// expects to replace throws <see cref="LabelChangedException"/> when that value is not stored any more.
/// </summary>
public class FinancialLabelHttpClient(HttpClient httpClient)
{
    public Task<int> GetCount(CancellationToken cancellationToken = default) =>
        httpClient.GetFromJsonAsync<int>($"{httpClient.BaseAddress}api/FinancialLabel/get-count", cancellationToken);

    public Task<FinancialLabel?> Get(int labelId, CancellationToken cancellationToken = default) =>
        httpClient.GetFromJsonAsync<FinancialLabel>($"{httpClient.BaseAddress}api/FinancialLabel/get-by-id?id={labelId}", cancellationToken);

    public async Task<List<FinancialLabel>> Get(int index, int count, CancellationToken cancellationToken = default)
    {
        var result = await httpClient.GetFromJsonAsync<List<FinancialLabel>>($"{httpClient.BaseAddress}api/FinancialLabel/get-by-index-and-count?index={index}&count={count}", cancellationToken);

        return result ?? [];
    }

    public async Task<bool> Add(AddFinancialLabel addFinancialLabel, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await httpClient.PostAsJsonAsync($"{httpClient.BaseAddress}api/FinancialLabel/add", addFinancialLabel, cancellationToken);
            await ThrowIfRefused(response, cancellationToken);

            if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<bool>(cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            return false;
        }

        return false;
    }

    public Task<bool> UpdateName(int id, string name, CancellationToken cancellationToken = default) =>
        UpdateName(id, name, null, cancellationToken);

    public async Task<bool> UpdateName(int id, string name, string? expectedName, CancellationToken cancellationToken = default)
    {
        try
        {
            var encoded = Uri.EscapeDataString(name ?? string.Empty);
            var expected = expectedName is null ? null : $"&expectedName={Uri.EscapeDataString(expectedName)}";
            var response = await httpClient.PostAsync($"{httpClient.BaseAddress}api/FinancialLabel/update-name?id={id}&name={encoded}{expected}", null, cancellationToken);
            await ThrowIfRefused(response, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (await response.Content.ReadFromJsonAsync<bool>(cancellationToken: cancellationToken)) return true;

            // The server also answers false when nothing had to change, so only a label that is gone or named otherwise failed.
            var stored = await Get(id, cancellationToken);
            return stored is not null && stored.Name == name?.Trim();
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            return false;
        }
    }

    public async Task<bool> AddClassification(AddFinancialLabelClassification classification, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await httpClient.PostAsJsonAsync($"{httpClient.BaseAddress}api/FinancialLabel/add-classification", classification, cancellationToken);
            await ThrowIfRefused(response, cancellationToken);

            if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<bool>(cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            return false;
        }

        return false;
    }

    public async Task<bool> Delete(int id, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await httpClient.DeleteAsync($"{httpClient.BaseAddress}api/FinancialLabel/delete?id={id}", cancellationToken);
            await ThrowIfRefused(response, cancellationToken);
            response.EnsureSuccessStatusCode();
            return true;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            return false;
        }
    }

    public async Task<List<LabelSuggestion>> GetSuggestions(int sampleSize = 100, int maxSuggestions = 5, CancellationToken cancellationToken = default)
    {
        var result = await httpClient.GetFromJsonAsync<List<LabelSuggestion>>(
            $"{httpClient.BaseAddress}api/FinancialLabel/suggestions?sampleSize={sampleSize}&maxSuggestions={maxSuggestions}",
            cancellationToken);

        return result ?? [];
    }

    private static async Task ThrowIfRefused(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed)) return;
        var reason = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim('"');
        throw response.StatusCode == HttpStatusCode.Conflict ? new InvalidOperationException(reason) : new LabelChangedException(reason);
    }
}