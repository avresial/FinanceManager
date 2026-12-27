namespace FinanceManager.Application.Assets.Pricing;

/// <summary>How a request for the missing days of one listing ended.</summary>
public enum MissingDaysOutcome
{
    Answered,
    NoSymbol,
    NoCurrency,

    /// <summary>The symbol failed less than 15 minutes ago and is not asked again yet.</summary>
    FailedRecently,
    SymbolRejected,
    SourceFailed,

    /// <summary>The source was edited or another save collided, so nothing was saved.</summary>
    Changed,
    LimitReached,
    SourceUnavailable
}