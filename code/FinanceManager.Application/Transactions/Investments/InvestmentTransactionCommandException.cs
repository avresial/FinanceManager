namespace FinanceManager.Application.Transactions.Investments;

public sealed class InvestmentTransactionCommandException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>The save failed in a way that leaves open whether the transaction was stored.</summary>
    public const string SaveUnconfirmedCode = "save_unconfirmed";

    public string Code { get; } = code;
}