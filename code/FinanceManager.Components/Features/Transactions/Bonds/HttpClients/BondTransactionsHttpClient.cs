using FinanceManager.Components.Features.Transactions.Shared.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Contracts.Transactions;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.Transactions.Bonds.HttpClients;

/// <summary>The caller's bond entries pooled per bond definition. No account is involved.</summary>
public class BondTransactionsHttpClient(HttpClient httpClient)
{
    private string Endpoint => $"{httpClient.BaseAddress}api/transactions/bonds";

    public async Task<IReadOnlyList<BondRedemptionCandidateDto>> GetRedemptionCandidatesAsync(CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync($"{Endpoint}/redemption-candidates", cancellationToken);
        await OwnerTransactionsHttpResponse.EnsureSuccess(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<BondRedemptionCandidateDto>>(cancellationToken)
            ?? throw new InvalidOperationException("The server returned no redemption report.");
    }

    public async Task<bool> ConfirmFullRedemptionAsync(BondRedemptionCandidateDto sale, CancellationToken cancellationToken)
    {
        var request = new ConfirmBondRedemptionRequest(sale.BondDetailsId, sale.PostingDate, sale.SaleUnits,
            sale.ResidualUnits, ConfirmFullRedemption: true);
        using var response = await httpClient.PostAsJsonAsync(
            $"{Endpoint}/{sale.SaleEntryId}/confirm-full-redemption", request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict) return false;
        await OwnerTransactionsHttpResponse.EnsureSuccess(response, cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<MaturedBondHoldingDto>> GetMaturedHoldingsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"{Endpoint}/matured-holdings", cancellationToken);
        await OwnerTransactionsHttpResponse.EnsureSuccess(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<MaturedBondHoldingDto>>(cancellationToken)
            ?? throw new InvalidOperationException("The server returned no holdings.");
    }

    public async Task<BondTransactionLogItemDto> CreateAsync(SaveBondEntryRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(Endpoint, request, cancellationToken);
        return await ReadEntry(response, cancellationToken);
    }

    public async Task<BondTransactionLogItemDto> UpdateAsync(long entryId, SaveBondEntryRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PutAsJsonAsync($"{Endpoint}/{entryId}", request, cancellationToken);
        return await ReadEntry(response, cancellationToken);
    }

    public async Task DeleteAsync(long entryId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.DeleteAsync($"{Endpoint}/{entryId}", cancellationToken);
        await OwnerTransactionsHttpResponse.EnsureSuccess(response, cancellationToken);
    }

    /// <summary>Imports rows for any of the caller's bond definitions. Overlapping rows come back as conflicts.</summary>
    public async Task<BondImportResult> ImportAsync(IReadOnlyList<BondEntryImportRecordDto> entries, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync($"{Endpoint}/import", entries, cancellationToken);
        return await ReadImportResult(response, cancellationToken);
    }

    /// <summary>
    /// Confirms the accepted rows after review: the original rows of each accepted key, including the occurrences that already exist.
    /// A result with conflicts means that saved entries changed since the review: nothing was saved, and it holds the fresh comparison.
    /// </summary>
    public async Task<BondImportResult> ResolveImportAsync(BondImportResolveRequestDto request, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync($"{Endpoint}/import/resolve", request, cancellationToken);
        return await ReadImportResult(response, cancellationToken);
    }

    /// <summary>The posting dates of the caller's oldest and newest entry of one bond definition; null when there are none.</summary>
    public async Task<TransactionEntryDateRangeDto?> GetExportRangeAsync(int bondDetailsId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"{Endpoint}/export/range?bondDetailsId={bondDetailsId}", cancellationToken);
        await OwnerTransactionsHttpResponse.EnsureSuccess(response, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;

        return await response.Content.ReadFromJsonAsync<TransactionEntryDateRangeDto>(cancellationToken)
            ?? throw new InvalidOperationException("The server returned no range.");
    }

    public async Task<CsvDownload> ExportCsvAsync(int bondDetailsId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(
            $"{Endpoint}/export?bondDetailsId={bondDetailsId}&startDate={Uri.EscapeDataString(OwnerTransactionsHttpResponse.Utc(startDate))}&endDate={Uri.EscapeDataString(OwnerTransactionsHttpResponse.Utc(endDate))}", cancellationToken);
        return await OwnerTransactionsHttpResponse.ReadCsv(response, $"bond-{bondDetailsId}.csv", cancellationToken);
    }

    private static async Task<BondTransactionLogItemDto> ReadEntry(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await OwnerTransactionsHttpResponse.EnsureSuccess(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<BondTransactionLogItemDto>(cancellationToken)
            ?? throw new InvalidOperationException("The server returned no entry.");
    }

    private static async Task<BondImportResult> ReadImportResult(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode != HttpStatusCode.Conflict)
            await OwnerTransactionsHttpResponse.EnsureSuccess(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<BondImportResult>(cancellationToken)
            ?? throw new InvalidOperationException("The server returned no import result.");
    }
}