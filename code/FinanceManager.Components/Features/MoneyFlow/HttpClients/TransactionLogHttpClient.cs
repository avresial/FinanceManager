using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using System.Globalization;
using System.Net.Http.Json;

namespace FinanceManager.Components.Features.MoneyFlow.HttpClients;

public class TransactionLogHttpClient(HttpClient httpClient)
{
    public async Task<List<TransactionLogEntryDto>> GetLastTransactions(int userId, int count)
    {
        string endpoint = $"{httpClient.BaseAddress}api/TransactionLog/Get/{userId}?count={count}";
        var result = await httpClient.GetFromJsonAsync<List<TransactionLogEntryDto>>(endpoint);
        return result ?? [];
    }

    public async Task<bool> HasAnyTransactions(int userId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<bool>($"api/TransactionLog/Exists/{userId}", cancellationToken);

    public async Task<List<string>> GetCurrencies(int userId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<string>>($"api/TransactionLog/Currencies/{userId}", cancellationToken) ?? [];

    public async Task<List<string>> GetLabelNames(int userId, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<string>>($"api/TransactionLog/Labels/{userId}", cancellationToken) ?? [];

    public async Task<TransactionHistoryPage> GetItemsPage(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default) =>
        ToHistoryPage(await GetItemsPageDto(userId, query, cancellationToken));

    /// <summary>The page as served, for callers that persist it (the Transactions page snapshot) and map it with <see cref="ToHistoryPage"/>.</summary>
    public async Task<TransactionLogItemsPageDto> GetItemsPageDto(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<TransactionLogItemsPageDto>(BuildEndpoint(userId, query), cancellationToken) ?? new([], null);

    /// <summary>
    /// The net change of the whole range for the query's filters (its page size and cursor are ignored). Throws on a failed request;
    /// null only when the response had no body.
    /// </summary>
    public async Task<List<TransactionRangeChangeDto>?> GetRangeChange(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<TransactionRangeChangeDto>>(BuildRangeChangeEndpoint(userId, query), cancellationToken);

    internal static string BuildRangeChangeEndpoint(int userId, TransactionLogQuery query) =>
        AppendFilters($"api/TransactionLog/RangeChange/{userId}?start={FormatDate(query.Start)}&end={FormatDate(query.End)}", query);

    /// <summary>
    /// The UTC days with at least one transaction for the query's range and filters (its page size and cursor are ignored). Throws on a failed request.
    /// </summary>
    public async Task<List<DateOnly>> GetDays(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<List<DateOnly>>(
            AppendFilters($"api/TransactionLog/Days/{userId}?start={FormatDate(query.Start)}&end={FormatDate(query.End)}", query), cancellationToken) ?? [];

    public async Task<TransactionCashBalanceDto> GetCashBalance(int userId, DateTime start, DateTime end,
        IReadOnlyList<string> currencies) =>
        await httpClient.GetFromJsonAsync<TransactionCashBalanceDto>(
            AppendFilters($"api/TransactionLog/CashBalance/{userId}?start={FormatDate(start)}&end={FormatDate(end)}",
                new(start, end, Currencies: currencies)))
        ?? throw new System.Text.Json.JsonException("The cash balance response body was null.");

    /// <summary>The bond or investment value hero for one kind and the selected currencies. Throws on a failed request.</summary>
    public async Task<TransactionHoldingsValueDto> GetHoldingsValue(int userId, TransactionKind kind, DateTime start, DateTime end,
        IReadOnlyList<string> currencies) =>
        await httpClient.GetFromJsonAsync<TransactionHoldingsValueDto>(
            AppendFilters($"api/TransactionLog/HoldingsValueByCurrency/{userId}?start={FormatDate(start)}&end={FormatDate(end)}",
                new(start, end, Kinds: [kind], Currencies: currencies)))
        ?? throw new System.Text.Json.JsonException("The holdings value response body was null.");

    /// <summary>
    /// The five largest inflows and outflows of the whole range for the query's filters (its page size and cursor are ignored), ranked in
    /// the owner's settings currency. Throws on a failed request; null only when the response had no body.
    /// </summary>
    public async Task<TransactionTopMoversDto?> GetTopMovers(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default) =>
        await httpClient.GetFromJsonAsync<TransactionTopMoversDto>(BuildTopMoversEndpoint(userId, query), cancellationToken);

    internal static string BuildTopMoversEndpoint(int userId, TransactionLogQuery query) =>
        AppendFilters($"api/TransactionLog/TopMovers/{userId}?start={FormatDate(query.Start)}&end={FormatDate(query.End)}", query);

    internal static TransactionHistoryPage ToHistoryPage(TransactionLogItemsPageDto page)
    {
        var items = page.Items.Select<TransactionLogItemDto, TransactionHistoryItem>(item => item switch
        {
            CurrencyTransactionLogItemDto e => new CurrencyTransactionHistoryItem(
                e.Currency ?? string.Empty, new(e.EntryId, e.PostingDate, e.ValueChange)
                {
                    Description = e.Description,
                    ContractorDetails = e.ContractorDetails,
                    CurrencyId = e.CurrencyId,
                    Labels = [.. e.Labels.Select(FinancialLabelMapping.ToDomain)]
                }, e.BalanceAfter),
            BondTransactionLogItemDto e => new BondTransactionHistoryItem(
                new(e.EntryId, e.PostingDate, e.ValueChange, e.BondDetailsId)
                {
                    Description = e.Description,
                    Labels = [.. e.Labels.Select(FinancialLabelMapping.ToDomain)]
                }, e.BondName, e.PositionAfter),
            InvestmentTransactionLogItemDto investment => new InvestmentTransactionHistoryItem(investment.Transaction),
            DividendTransactionLogItemDto e => new DividendTransactionHistoryItem(
                new(e.Id, e.AssetListingId, e.HoldingName, e.Ticker, e.PaymentDate, e.Amount, e.Currency, e.Notes)),
            _ => throw new NotSupportedException($"Transaction log item {item.GetType().Name} is not supported.")
        }).ToList();

        TransactionLogCursor? next = page.NextCursor is TransactionLogCursorDto cursor
            ? new(cursor.Date, (TransactionKind)cursor.Kind, cursor.EntryId)
            : null;
        return new TransactionHistoryPage(items, next);
    }

    private static string BuildEndpoint(int userId, TransactionLogQuery query)
    {
        var endpoint = $"api/TransactionLog/ItemsPage/{userId}?start={FormatDate(query.Start)}&end={FormatDate(query.End)}&pageSize={query.PageSize.ToString(CultureInfo.InvariantCulture)}";
        if (query.Cursor is TransactionLogCursor cursor)
            endpoint += $"&cursorDate={FormatDate(cursor.Date)}&cursorKind={cursor.Kind}&cursorEntryId={cursor.EntryId.ToString(CultureInfo.InvariantCulture)}";
        return AppendFilters(endpoint, query);
    }

    // The kind, currency, search and direction filters, shared by the feed and its range summary so both always select the same transactions.
    private static string AppendFilters(string endpoint, TransactionLogQuery query)
    {
        foreach (var type in query.Kinds ?? [])
            endpoint += $"&kinds={Uri.EscapeDataString(type.ToString())}";
        foreach (var currency in query.Currencies ?? [])
            endpoint += $"&currencies={Uri.EscapeDataString(currency)}";
        if (!string.IsNullOrWhiteSpace(query.Search))
            endpoint += $"&search={Uri.EscapeDataString(query.Search)}";
        if (query.Direction is TransactionFlow direction)
            endpoint += $"&direction={direction}";
        foreach (var label in query.Labels ?? [])
            endpoint += $"&labels={Uri.EscapeDataString(label)}";
        return endpoint;
    }

    private static string FormatDate(DateTime date) => Uri.EscapeDataString(date.ToString("O", CultureInfo.InvariantCulture));
}