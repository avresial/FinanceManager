namespace FinanceManager.Domain.MoneyFlow.Services;

public interface IInflationIndexProvider
{
    /// <summary>
    /// The published monthly index levels, each dated the first day of its month, needed to give every day in
    /// [<paramref name="start"/>, <paramref name="end"/>] a level. They reach outside the range: through the month
    /// after <paramref name="end"/>, so the last month can be interpolated, and far enough before
    /// <paramref name="start"/> to hold the twelve months up to the last published one, so the months that are not
    /// published yet, which are missing, can be estimated.
    /// </summary>
    Task<IReadOnlyDictionary<DateTime, decimal>> GetIndexSeriesAsync(
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default);
}