using FinanceManager.Api.Features.Transactions.Import.Services;

namespace FinanceManager.Api.Features.Transactions.Cash.Services;

public sealed class CashImportJobChannel : ImportJobChannel<CashImportJobRequest>, ICashImportJobChannel;