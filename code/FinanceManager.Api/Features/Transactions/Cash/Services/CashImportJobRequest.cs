using FinanceManager.Domain.Transactions.Cash.Dtos;

namespace FinanceManager.Api.Features.Transactions.Cash.Services;

public sealed record CashImportJobRequest(
    Guid JobId, int UserId, int CurrencyId, IReadOnlyList<CurrencyEntryImportRecordDto> Entries, int? GuestUserId = null);