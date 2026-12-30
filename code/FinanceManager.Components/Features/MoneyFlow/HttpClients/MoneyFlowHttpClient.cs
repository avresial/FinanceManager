using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Components.Features.MoneyFlow.HttpClients;

public class MoneyFlowHttpClient(HttpClient httpClient)
{
    public async Task<List<TimeSeriesModel>> GetClosingBalance(int userId, Currency currency, DateTime start, DateTime end) =>
        (await GetClosingBalanceSummary(userId, currency, start, end)).Series;

    public Task<(List<TimeSeriesModel> Series, List<string> SkippedCurrencies)> GetClosingBalanceSummary(
        int userId, Currency currency, DateTime start, DateTime end) =>
        GetTimeSeriesSummary(
            $"{httpClient.BaseAddress}api/MoneyFlow/GetClosingBalance/{userId}/{currency.Id}/{start:O}/{end:O}",
            "The closing-balance response body was null.");

    public async Task<List<TimeSeriesModel>> GetInflow(int userId, Currency currency, DateTime start, DateTime end)
    {
        string endpoint = $"{httpClient.BaseAddress}api/MoneyFlow/GetInflow/{userId}/{currency.Id}/{start:O}/{end:O}";
        var result = await httpClient.GetFromJsonAsync<List<TimeSeriesModel>>(endpoint);
        return result ?? [];
    }

    public async Task<List<TimeSeriesModel>> GetNetCashFlow(int userId, Currency currency, DateTime start, DateTime end) =>
        (await GetNetCashFlowSummary(userId, currency, start, end)).Series;

    public Task<(List<TimeSeriesModel> Series, List<string> SkippedCurrencies)> GetNetCashFlowSummary(
        int userId, Currency currency, DateTime start, DateTime end) =>
        GetTimeSeriesSummary(
            $"{httpClient.BaseAddress}api/MoneyFlow/GetNetCashFlow/{userId}/{currency.Id}/{start:O}/{end:O}",
            "The net-cash-flow response body was null.");

    public async Task<List<TimeSeriesModel>> GetCapital(int userId, Currency currency, DateTime start, DateTime end)
    {
        string endpoint = $"{httpClient.BaseAddress}api/MoneyFlow/GetCapital/{userId}/{currency.Id}/{start:O}/{end:O}";
        var result = await httpClient.GetFromJsonAsync<List<TimeSeriesModel>>(endpoint);
        return result ?? [];
    }

    public async Task<List<TimeSeriesModel>> GetNetWorthSeries(int userId, Currency currency, DateTime start, DateTime end) =>
        (await GetNetWorthSummary(userId, currency, start, end)).Series;

    public Task<(List<TimeSeriesModel> Series, List<string> SkippedCurrencies)> GetNetWorthSummary(
        int userId, Currency currency, DateTime start, DateTime end) =>
        GetTimeSeriesSummary(
            $"{httpClient.BaseAddress}api/MoneyFlow/GetNetWorthSeries/{userId}/{currency.Id}/{start:O}/{end:O}");

    public async Task<List<TimeSeriesModel>> GetOutflow(int userId, Currency currency, DateTime start, DateTime end)
    {
        string endpoint = $"{httpClient.BaseAddress}api/MoneyFlow/GetOutflow/{userId}/{currency.Id}/{start:O}/{end:O}";
        var result = await httpClient.GetFromJsonAsync<List<TimeSeriesModel>>(endpoint);
        return result ?? [];
    }

    public async Task<(List<LabelSpending> Items, List<string> SkippedCurrencies)> GetLabelsValue(
        int userId, DateTime end, int? currencyId = null, CancellationToken ct = default)
    {
        using var response = await httpClient.GetAsync($"api/MoneyFlow/GetLabelsValue?userId={userId}&end={end:O}&currencyId={currencyId}", ct);
        response.EnsureSuccessStatusCode();
        var items = await response.Content.ReadFromJsonAsync<List<LabelSpending>>(ct);
        return (items ?? throw new JsonException("The financial-label response body was null."), ReadSkipped(response));
    }

    public async Task<List<LabelPayment>> GetLabelPayments(int userId, DateTime end, int currencyId, int? labelId, CancellationToken ct) =>
        await httpClient.GetFromJsonAsync<List<LabelPayment>>(
            $"api/MoneyFlow/GetLabelPayments?userId={userId}&end={end:O}&currencyId={currencyId}&labelId={labelId}", ct)
        ?? throw new JsonException("The label payments response body was null.");

    public async Task<List<NameValueResult>> GetExpenseDistribution(int userId, Currency currency, DateTime start, DateTime end)
    {
        string endpoint = $"{httpClient.BaseAddress}api/ExpenseDistribution/GetExpenseDistribution/{userId}/{currency.Id}/{start:O}/{end:O}";
        var result = await httpClient.GetFromJsonAsync<List<NameValueResult>>(endpoint);
        return result ?? throw new JsonException("The expense-distribution response body was null.");
    }

    public async Task<MonthlyInvesting> GetMonthlyInvesting(int userId, int currencyId, CancellationToken cancellationToken) =>
        await httpClient.GetFromJsonAsync<MonthlyInvesting>(
            $"api/MoneyFlow/GetMonthlyInvesting?userId={userId}&currencyId={currencyId}", cancellationToken)
        ?? throw new JsonException("The monthly investing response body was null.");

    public async IAsyncEnumerable<InvestmentRate> GetInvestmentRate(int userId, Currency currency, DateTime start, DateTime end)
    {
        var results = await httpClient.GetFromJsonAsync<List<InvestmentRate>>($"{httpClient.BaseAddress}api/MoneyFlow/GetInvestmentRate?userId={userId}&currencyId={currency.Id}&start={start:O}&end={end:O}");
        if (results is null) throw new JsonException("The investment-rate response body was null.");
        foreach (var r in results) yield return r;
    }

    public async Task<List<InvestmentRate>> GetMonthlyInvestmentRate(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default)
    {
        var results = await httpClient.GetFromJsonAsync<List<InvestmentRate>>(
            $"{httpClient.BaseAddress}api/MoneyFlow/GetMonthlyInvestmentRate?userId={userId}&currencyId={currency.Id}&start={start:O}&end={end:O}",
            cancellationToken);
        return results ?? throw new JsonException("The investment-rate response body was null.");
    }

    public async IAsyncEnumerable<SavingsRate> GetSavingsRate(int userId, Currency currency, DateTime start, DateTime end)
    {
        var results = await httpClient.GetFromJsonAsync<List<SavingsRate>>($"{httpClient.BaseAddress}api/MoneyFlow/GetSavingsRate?userId={userId}&currencyId={currency.Id}&start={start:O}&end={end:O}");
        if (results is null) throw new JsonException("The savings-rate response body was null.");
        foreach (var rate in results) yield return rate;
    }

    public async Task<List<SavingsRate>> GetMonthlySavingsRate(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default)
    {
        var results = await httpClient.GetFromJsonAsync<List<SavingsRate>>(
            $"{httpClient.BaseAddress}api/MoneyFlow/GetMonthlySavingsRate?userId={userId}&currencyId={currency.Id}&start={start:O}&end={end:O}",
            cancellationToken);
        return results ?? throw new JsonException("The savings-rate response body was null.");
    }

    private async Task<(List<TimeSeriesModel> Series, List<string> SkippedCurrencies)> GetTimeSeriesSummary(
        string endpoint, string? nullBodyMessage = null)
    {
        using var response = await httpClient.GetAsync(endpoint);
        response.EnsureSuccessStatusCode();
        var series = await response.Content.ReadFromJsonAsync<List<TimeSeriesModel>>();
        if (series is null && nullBodyMessage is not null) throw new JsonException(nullBodyMessage);
        return (series ?? [], ReadSkipped(response));
    }

    private static List<string> ReadSkipped(HttpResponseMessage response) =>
        response.Headers.TryGetValues(MoneyFlowHeaders.SkippedCurrencies, out var values)
            ? values.SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList()
            : [];

}