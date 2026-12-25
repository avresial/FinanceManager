namespace FinanceManager.Application.Assets.Pricing;

/// <summary>The request limit of a price source is used up. The source works, so it is worth asking again soon.</summary>
public sealed class PriceSourceLimitException() : Exception(LimitReached)
{
    public const string LimitReached = "Request limit reached";
}
