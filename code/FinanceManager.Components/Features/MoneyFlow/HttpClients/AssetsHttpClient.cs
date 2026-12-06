using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Portfolio.FeeDrag.Dtos;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.MoneyFlow.HttpClients;

public class AssetsHttpClient(HttpClient httpClient)
{
    public Task<List<AssetAppreciationGroupDto>?> GetAssetAppreciationAsync(int userId, TransactionKind kind, DateTime asOf,
        IReadOnlyList<string>? currencies, CancellationToken cancellationToken = default)
    {
        var endpoint = $"api/Assets/GetAssetAppreciation/{userId}?kind={kind}&asOf={Uri.EscapeDataString(asOf.ToString("O", CultureInfo.InvariantCulture))}";
        foreach (var currency in currencies ?? [])
            endpoint += $"&currencies={Uri.EscapeDataString(currency)}";
        return httpClient.GetFromJsonAsync<List<AssetAppreciationGroupDto>>(endpoint, cancellationToken);
    }

    public async Task<bool> HasAssets(int userId)
    {
        try
        {
            return await httpClient.GetFromJsonAsync<bool>($"{httpClient.BaseAddress}api/Assets/HasAssets/{userId}");
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end)
    {
        var result = await httpClient.GetFromJsonAsync<List<TimeSeriesModel>>($"{httpClient.BaseAddress}api/Assets/GetAssetsTimeSeries/{userId}/{currency.Id}/{start:O}/{end:O}");
        return result ?? [];
    }

    public async Task<MoneyWeightedReturnResult> GetMoneyWeightedReturn(
        int userId,
        Currency currency,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default)
    {
        var result = await httpClient.GetFromJsonAsync<MoneyWeightedReturnResult>(
            $"{httpClient.BaseAddress}api/Assets/GetMoneyWeightedReturn/{userId}/{currency.Id}/{start:O}/{end:O}",
            cancellationToken);
        return result ?? throw new InvalidOperationException("Money-weighted return response was missing.");
    }

    public async Task<TimeWeightedReturnResult> GetTimeWeightedReturn(
        int userId,
        Currency currency,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default)
    {
        var result = await httpClient.GetFromJsonAsync<TimeWeightedReturnResult>(
            $"{httpClient.BaseAddress}api/Assets/GetTimeWeightedReturn/{userId}/{currency.Id}/{start:O}/{end:O}",
            cancellationToken);
        return result ?? throw new InvalidOperationException("Time-weighted return response was missing.");
    }

    public async Task<PortfolioReturnAttributionResult> GetReturnAttribution(
        int userId,
        Currency currency,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default)
    {
        var result = await httpClient.GetFromJsonAsync<PortfolioReturnAttributionResult>(
            $"{httpClient.BaseAddress}api/Assets/GetReturnAttribution/{userId}/{currency.Id}/{start:O}/{end:O}",
            cancellationToken);
        return result ?? throw new InvalidOperationException("Return attribution response was missing.");
    }

    public async Task<List<NameValueResult>> GetEndAssetsPerPosition(int userId, Currency currency, DateTime asOfDate)
    {
        var result = await httpClient.GetFromJsonAsync<List<NameValueResult>>($"{httpClient.BaseAddress}api/Assets/GetEndAssetsPerPosition/{userId}/{currency.Id}/{asOfDate:O}");
        return result ?? throw new InvalidOperationException("Assets distribution response was missing.");
    }

    public async Task<List<NameValueResult>> GetEndAssetsPerType(int userId, Currency currency, DateTime asOfDate)
    {
        var result = await httpClient.GetFromJsonAsync<List<NameValueResult>>($"{httpClient.BaseAddress}api/Assets/GetEndAssetsPerType/{userId}/{currency.Id}/{asOfDate:O}");
        return result ?? throw new InvalidOperationException("Assets distribution response was missing.");
    }

    public async Task<InvestmentPaycheckEstimate?> GetInvestmentPaycheckEstimate(int userId, Currency currency, DateTime asOfDate, decimal withdrawalRate = 0.05m, int salaryMonths = 3)
    {
        string endpoint = $"{httpClient.BaseAddress}api/Assets/GetInvestmentPaycheckEstimate/{userId}/{currency.Id}/{asOfDate:O}?withdrawalRate={withdrawalRate.ToString(CultureInfo.InvariantCulture)}&salaryMonths={salaryMonths}";
        return await httpClient.GetFromJsonAsync<InvestmentPaycheckEstimate>(endpoint);
    }

    public async Task<UnrealizedGainLossResult?> GetInvestmentGainLossAsync(
        int userId,
        Currency currency,
        DateTime asOfDate,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(
            $"{httpClient.BaseAddress}api/Assets/GetInvestmentGainLoss/{userId}/{currency.Id}/{asOfDate:O}",
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.NoContent) return null;

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UnrealizedGainLossResult>(cancellationToken: cancellationToken);
    }

    public async Task<FeeDragAnalysisResult?> GetFeeDragAnalysis(
        int userId,
        Currency currency,
        DateTime asOfDate,
        decimal assumedAnnualReturnRate = 0.07m,
        CancellationToken cancellationToken = default)
    {
        string endpoint = $"{httpClient.BaseAddress}api/Assets/GetFeeDragAnalysis/{userId}/{currency.Id}/{asOfDate:O}?assumedAnnualReturnRate={assumedAnnualReturnRate.ToString(CultureInfo.InvariantCulture)}";
        return await httpClient.GetFromJsonAsync<FeeDragAnalysisResult>(endpoint, cancellationToken);
    }
}