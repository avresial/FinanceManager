using FinanceManager.Components.Shared.Models;
using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Components.Features.Transactions.Shared.Models;

public sealed class TransactionDailyValuesSnapshot : SnapshotBase
{
    public int UserId { get; set; }
    public string Scope { get; set; } = string.Empty;
    public TransactionDailyValuesDto Values { get; set; } = new(string.Empty, [], [], null, []);
}