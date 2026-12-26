using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Domain.Transactions.Bonds.Entities;

namespace FinanceManager.Components.Features.Dashboard.Components;

// The feed replaces items on refresh, but cash and bond entries and label names can also change in place.
// Keep the displayed values, and the resolved enrichment rather than the mutable lookup dictionaries.
internal sealed class TransactionRowSnapshot(TransactionHistoryItem item, BondDetails? details, InvestmentTransactionValuationDto? valuation)
{
    private readonly TransactionHistoryItem _item = item;
    private readonly BondDetails? _details = details;
    private readonly InvestmentTransactionValuationDto? _valuation = valuation;
    private readonly (DateTime Date, decimal Amount, string? Description, string? Contractor, int BondId) _entry = EntryValues(item);
    private readonly string[] _labels = [.. LabelNames(item)];

    public bool Matches(TransactionHistoryItem current, BondDetails? bond, InvestmentTransactionValuationDto? price) =>
        ReferenceEquals(_item, current) && ReferenceEquals(_details, bond) && _valuation == price &&
        _entry == EntryValues(current) && _labels.SequenceEqual(LabelNames(current));

    private static (DateTime, decimal, string?, string?, int) EntryValues(TransactionHistoryItem item) => item switch
    {
        CurrencyTransactionHistoryItem cash => (cash.Date, cash.Entry.ValueChange, cash.Entry.Description, cash.Entry.ContractorDetails, 0),
        BondTransactionHistoryItem bond => (bond.Date, bond.Entry.ValueChange, bond.Entry.Description, null, bond.Entry.BondDetailsId),
        _ => default
    };

    private static IEnumerable<string> LabelNames(TransactionHistoryItem item) => item switch
    {
        CurrencyTransactionHistoryItem cash => cash.Entry.Labels?.Select(label => label.Name) ?? [],
        BondTransactionHistoryItem bond => bond.Entry.Labels?.Select(label => label.Name) ?? [],
        InvestmentTransactionHistoryItem trade => trade.Transaction.Labels?.Select(label => label.Name) ?? [],
        _ => []
    };
}