using FinanceManager.Application.Alerts.Models;
using FinanceManager.Components.Features.Alerts.Models;
using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Dtos;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Alerts.HttpClients;

public sealed class FinancialAlertsHttpClient(HttpClient httpClient)
{
    private const string _endpoint = "api/FinancialAlerts";

    public async Task<List<FinancialAlertDto>> GetAsync(CancellationToken cancellationToken = default)
    {
        var result = await httpClient.GetFromJsonAsync<List<FinancialAlertDto>>(_endpoint, cancellationToken);
        return result ?? throw new InvalidDataException("Alert definitions response was empty.");
    }

    public async Task<AlertSaveResult> CreateAsync(
        CreateFinancialAlert command,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(_endpoint, command, cancellationToken);
        return await ReadSavedAsync(response, cancellationToken);
    }

    public async Task<AlertSaveResult> UpdateAsync(
        Guid id,
        UpdateFinancialAlert command,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync($"{_endpoint}/{id}", command, cancellationToken);
        return await ReadSavedAsync(response, cancellationToken);
    }

    public async Task<AlertSaveResult> SetEnabledAsync(
        Guid id,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PatchAsJsonAsync($"{_endpoint}/{id}/enabled", enabled, cancellationToken);
        return AlertSaveResult.From(response.StatusCode);
    }

    public async Task<AlertSaveResult> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.DeleteAsync($"{_endpoint}/{id}", cancellationToken);
        return AlertSaveResult.From(response.StatusCode);
    }

    public async Task<List<AlertLimit>> GetLimitsAsync(int currencyId, CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsync($"{_endpoint}/limits/{currencyId}", null, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<AlertLimit>>(cancellationToken)
            ?? throw new InvalidDataException("Alert limits response was empty.");
    }

    public async Task<List<AlertEvaluationOutcome>> EvaluateAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsync($"{_endpoint}/evaluate", content: null, cancellationToken);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<List<AlertEvaluationOutcome>>(cancellationToken: cancellationToken);
        return result ?? throw new InvalidDataException("Alert evaluation response was empty.");
    }

    public async Task<AlertEvaluationOutcome?> EvaluateAsync(
        Guid id,
        bool includeAllMatchingTransactions = false,
        CancellationToken cancellationToken = default)
    {
        var endpoint = $"{_endpoint}/{id}/evaluate";
        if (includeAllMatchingTransactions)
            endpoint += "?includeAllMatchingTransactions=true";

        using var response = await httpClient.PostAsync(endpoint, content: null, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AlertEvaluationOutcome>(cancellationToken: cancellationToken);
    }

    private static async Task<AlertSaveResult> ReadSavedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var result = AlertSaveResult.From(response.StatusCode);
        if (result.Status != AlertSaveStatus.Saved) return result;

        var alert = await response.Content.ReadFromJsonAsync<FinancialAlertDto>(cancellationToken: cancellationToken);
        return alert is null ? new(AlertSaveStatus.Unknown) : result with { Alert = alert };
    }
}