using FinanceManager.Components.Features.Transactions.Bonds.Models;
using FinanceManager.Domain.Transactions.Bonds.Commands;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Components.Features.Transactions.Bonds.HttpClients;

public class BondDetailsHttpClient(HttpClient httpClient, ILogger<BondDetailsHttpClient>? logger = null)
{
    public Task<BondDetails?> GetById(int id, CancellationToken cancellationToken = default) =>
        httpClient.GetFromJsonAsync<BondDetails>($"{httpClient.BaseAddress}api/BondDetails/{id}", cancellationToken);

    public async Task<List<BondDetails>> GetAll(CancellationToken cancellationToken = default)
    {
        var result = await httpClient.GetFromJsonAsync<List<BondDetails>>($"{httpClient.BaseAddress}api/BondDetails", cancellationToken);
        return result ?? [];
    }

    public async Task<List<string>> GetIssuers(CancellationToken cancellationToken = default)
    {
        var result = await httpClient.GetFromJsonAsync<List<string>>($"{httpClient.BaseAddress}api/BondDetails/issuers", cancellationToken);
        return result ?? [];
    }

    public Task<BondSaveResult> Add(BondDetails bond, CancellationToken cancellationToken = default) =>
        Save(() => httpClient.PostAsJsonAsync($"{httpClient.BaseAddress}api/BondDetails", bond, cancellationToken), cancellationToken);

    // Every change to a stored bond names the version it is based on: the API refuses it when the bond has changed since.
    public Task<BondSaveResult> Update(UpdateBondDetails updateBondDetails, string version, CancellationToken cancellationToken = default) =>
        Save(() => httpClient.PutAsJsonAsync($"{httpClient.BaseAddress}api/BondDetails?version={version}", updateBondDetails, cancellationToken), cancellationToken);

    public Task<BondSaveResult> Delete(int id, string version, CancellationToken cancellationToken = default) =>
        Save(() => httpClient.DeleteAsync($"{httpClient.BaseAddress}api/BondDetails/{id}?version={version}", cancellationToken), cancellationToken);

    public Task<BondSaveResult> AddCalculationMethod(int bondDetailsId, string version, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default) =>
        Save(() => httpClient.PostAsJsonAsync($"{httpClient.BaseAddress}api/BondDetails/{bondDetailsId}/calculation-methods?version={version}", calculationMethod, cancellationToken), cancellationToken);

    public Task<BondSaveResult> UpdateCalculationMethod(int bondDetailsId, string version, int calculationMethodId, BondCalculationMethod calculationMethod, CancellationToken cancellationToken = default) =>
        Save(() => httpClient.PutAsJsonAsync($"{httpClient.BaseAddress}api/BondDetails/{bondDetailsId}/calculation-methods/{calculationMethodId}?version={version}", calculationMethod, cancellationToken), cancellationToken);

    public Task<BondSaveResult> RemoveCalculationMethod(int bondDetailsId, string version, int calculationMethodId, CancellationToken cancellationToken = default) =>
        Save(() => httpClient.DeleteAsync($"{httpClient.BaseAddress}api/BondDetails/{bondDetailsId}/calculation-methods/{calculationMethodId}?version={version}", cancellationToken), cancellationToken);

    private async Task<BondSaveResult> Save(Func<Task<HttpResponseMessage>> send, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await send();
            if (response.StatusCode == HttpStatusCode.NoContent) return new(BondSaveOutcome.Saved);
            if (response.IsSuccessStatusCode)
                return new(BondSaveOutcome.Saved, await response.Content.ReadFromJsonAsync<BondDetails>(cancellationToken));

            // Only a conflict carries a sentence for the user; other failures describe the request.
            var reason = response.StatusCode == HttpStatusCode.Conflict ? (await response.Content.ReadAsStringAsync(cancellationToken)).Trim() : null;
            return new(BondSaveResult.From(response.StatusCode), Reason: string.IsNullOrEmpty(reason) ? null : reason);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            // The request can have arrived although the answer did not, or could not be read.
            logger?.LogError(ex, "A change to a bond was not confirmed");
            return new(BondSaveOutcome.Unconfirmed);
        }
    }
}