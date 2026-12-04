using FinanceManager.Domain.Transactions.Import.Dtos;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Transactions.Import.HttpClients;

public class CsvHeaderMappingHttpClient(HttpClient httpClient)
{
    public async Task<List<HeaderMappingResultDto>> GetSuggestedMappingsAsync(IEnumerable<string> headers, bool investment = false, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            $"{httpClient.BaseAddress}api/CsvHeaderMapping/SuggestMappings{InvestmentQuery(investment)}",
            headers, cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new Exception(await response.Content.ReadAsStringAsync(cancellationToken));

        return await response.Content.ReadFromJsonAsync<List<HeaderMappingResultDto>>(cancellationToken) ?? [];
    }

    public async Task SaveMappingsAsync(SaveMappingRequestDto mappingRequest, bool investment = false, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            $"{httpClient.BaseAddress}api/CsvHeaderMapping/SaveMappings{InvestmentQuery(investment)}",
            mappingRequest, cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new Exception(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private static string InvestmentQuery(bool investment) => investment ? "?investment=true" : string.Empty;
}