namespace FinanceManager.Application.Assets.Pricing;

public enum StockPriceSeriesStatus
{
    /// <summary>The source answered. It can still have no price for the period.</summary>
    Ok,

    /// <summary>The source answered that it does not serve this symbol.</summary>
    Rejected,

    /// <summary>The limit of the source is used up.</summary>
    RateLimited,

    /// <summary>The source is switched off, has no key, or does not exist.</summary>
    Unavailable,

    /// <summary>The request failed or timed out.</summary>
    Failed
}