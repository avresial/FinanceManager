using FinanceManager.Contracts.Labels;

namespace FinanceManager.Contracts.Dashboard;

/// <param name="BalanceAfter">The pooled balance of the currency after this entry (all of the owner's entries up to it); null outside the Transactions feed.</param>
public record CurrencyTransactionLogItemDto(long EntryId, DateTime PostingDate, decimal ValueChange,
    string Description, int CurrencyId, string? Currency, string? ContractorDetails, IReadOnlyList<FinancialLabelDto> Labels,
    decimal? BalanceAfter = null)
    : TransactionLogItemDto;