using FinanceManager.Domain.MoneyFlow.Entities;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.MoneyFlow.HttpClients;

public class WealthHistoryHttpClient(HttpClient httpClient)
{
    /// <summary>Throws when there is no usable answer, so a failed check is never taken for "no assets and no liabilities".</summary>
    public async Task<WealthHistory> GetAsync(int userId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<WealthHistory>($"{httpClient.BaseAddress}api/WealthHistory/{userId}", cancellationToken)
            ?? throw new InvalidOperationException("Wealth history response was missing.");
}