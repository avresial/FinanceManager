namespace FinanceManager.Contracts.Dashboard;

public static class MoneyFlowHeaders
{
    // The standalone series endpoint has an existing JSON array contract.
    // Numeric net worth endpoints keep their original response body. Names are percent-encoded.
    public const string MissingBonds = "X-Missing-Bonds";

    public const string SkippedCurrencies = "X-Skipped-Currencies";
}