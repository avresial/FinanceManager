using FinanceManager.Domain.Transactions.Investments.Entities;
using System.Net;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>The answer of one price source, with the reason when it has no prices.</summary>
/// <param name="RetryAfter">When a used-up limit frees up soon; null when it does not, such as a daily limit.</param>
/// <param name="KeepPace">The limit counts single requests per moment, so <paramref name="RetryAfter"/> is needed between all requests.</param>
public sealed record StockPriceSeries(StockPriceSeriesStatus Status, IReadOnlyList<StockPrice> Prices, TimeSpan? RetryAfter = null, bool KeepPace = false)
{
    public static StockPriceSeries Rejected { get; } = new(StockPriceSeriesStatus.Rejected, []);
    public static StockPriceSeries Unavailable { get; } = new(StockPriceSeriesStatus.Unavailable, []);
    public static StockPriceSeries Failed { get; } = new(StockPriceSeriesStatus.Failed, []);

    public static StockPriceSeries Ok(IReadOnlyList<StockPrice> prices) => new(StockPriceSeriesStatus.Ok, prices);

    public static StockPriceSeries RateLimited(TimeSpan? retryAfter, bool keepPace = false) =>
        new(StockPriceSeriesStatus.RateLimited, [], retryAfter, keepPace);

    public static StockPriceSeries FromHttpError(HttpStatusCode status) => status switch
    {
        HttpStatusCode.TooManyRequests => RateLimited(TimeSpan.FromMinutes(1)),
        // Sources answer 402 when the calls of the plan are used up.
        HttpStatusCode.PaymentRequired => RateLimited(null),
        HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound => Rejected,
        _ => Failed
    };
}