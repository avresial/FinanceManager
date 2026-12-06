using FinanceManager.Contracts.Labels;

namespace FinanceManager.Contracts.Dashboard;

/// <param name="PositionAfter">The pooled units of the bond definition after this entry (all of the owner's entries up to it); null outside the Transactions feed.</param>
public record BondTransactionLogItemDto(long EntryId, DateTime PostingDate, decimal ValueChange,
    string Description, int BondDetailsId, string? Currency, string? BondName, IReadOnlyList<FinancialLabelDto> Labels,
    decimal? PositionAfter = null)
    : TransactionLogItemDto;