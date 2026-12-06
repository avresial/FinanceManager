namespace FinanceManager.Domain.Dashboard.Dtos;

/// <param name="Subtitle">What tells rows of one kind apart: the first label of a cash entry, the bond name, the ticker of a trade, or the holding name of a dividend (its ticker when the name is blank).</param>
public record TransactionLogEntryDto(TransactionKind Kind, long EntryId, DateTime Date,
    decimal ValueChange, string Description, string? CurrencyOrUnit = null, string? Subtitle = null);