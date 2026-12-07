using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Application.Dashboard;

public class TransactionTopMoversService(ICashTransactionReader cash, IBondTransactionReader bonds,
    IInvestmentTransactionRepository investments, IDividendPaymentRepository dividends,
    IUserRepository users, ICurrencyRepository currencies, ICurrencyExchangeService exchange, IDateTimeProvider clock) : ITransactionTopMoversService
{
    /// <summary>How many entries each direction lists.</summary>
    public const int Take = 5;

    /// <summary>How many days before the range end a rate may come from: weekends and today's unpublished rate need a few.</summary>
    public const int RateLookBackDays = 7;

    public async Task<TransactionTopMovers> GetTopMovers(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var filter = TransactionLogService.BuildHistoryQuery(query);
        if (filter.End is not DateTime end || filter.End < filter.Start) throw new ArgumentException("End precedes start.", nameof(query));

        // The readers share a scoped DbContext, so they run one after another.
        List<(TransactionKind Kind, OwnerMover Mover)> candidates = [];
        if (TransactionLogService.IncludesKind(query, TransactionKind.Cash))
            candidates.AddRange((await cash.GetTopMovers(userId, filter, Take, cancellationToken)).Select(m => (TransactionKind.Cash, m)));
        if (TransactionLogService.IncludesKind(query, TransactionKind.Bond))
            candidates.AddRange((await bonds.GetTopMovers(userId, filter, Take, cancellationToken)).Select(m => (TransactionKind.Bond, m)));
        var unpricedTrades = 0;
        if (TransactionLogService.IncludesKind(query, TransactionKind.Investment))
        {
            candidates.AddRange((await investments.GetTopMoversByUser(userId, filter, Take, cancellationToken)).Select(m => (TransactionKind.Investment, m)));
            // The reader leaves out trades with no price; the card says how many, as the Range change card flags them.
            unpricedTrades = (await investments.GetRangeTotalsByUser(userId, filter, cancellationToken)).Sum(total => total.UnpricedCount);
        }
        if (TransactionLogService.IncludesKind(query, TransactionKind.Dividend))
            candidates.AddRange((await dividends.GetTopMovers(userId, filter, Take, cancellationToken)).Select(m => (TransactionKind.Dividend, m)));

        var target = await SettingsCurrency(userId, cancellationToken);
        // Each currency is converted once per request, whichever kinds its entries come from.
        var rates = await RatesTo(target, [.. candidates.Select(c => CodeOf(c.Mover.Currency)).OfType<string>().Distinct()], end, cancellationToken);

        var ranked = candidates
            .Where(c => CodeOf(c.Mover.Currency) is string code && rates[code] is not null)
            .Select(c => (c.Kind, c.Mover, Value: c.Mover.Value * rates[CodeOf(c.Mover.Currency)!]!.Value))
            .ToList();
        // Ties fall back to the newest entry, so the order is stable from one request to the next.
        var inflows = ranked.Where(r => r.Value > 0).OrderByDescending(r => r.Value)
            .ThenByDescending(r => r.Mover.Date).ThenBy(r => r.Kind).ThenByDescending(r => r.Mover.EntryId).Take(Take);
        var outflows = ranked.Where(r => r.Value < 0).OrderBy(r => r.Value)
            .ThenByDescending(r => r.Mover.Date).ThenBy(r => r.Kind).ThenByDescending(r => r.Mover.EntryId).Take(Take);

        return new(target.ShortName.ToUpperInvariant(),
            [.. inflows.Select(r => ToMover(r.Kind, r.Mover))],
            [.. outflows.Select(r => ToMover(r.Kind, r.Mover))],
            [.. rates.Where(rate => rate.Value is null).Select(rate => rate.Key).Order(StringComparer.Ordinal)],
            unpricedTrades);
    }

    private static TransactionMover ToMover(TransactionKind kind, OwnerMover mover) =>
        new(kind, mover.EntryId, mover.Date, mover.Title, mover.Detail, mover.Amount, kind == TransactionKind.Bond ? null : CodeOf(mover.Currency));

    private static string? CodeOf(string? currency) => string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();

    private async Task<Currency> SettingsCurrency(int userId, CancellationToken ct)
    {
        var user = await users.GetUser(userId);
        return user is not null && await currencies.GetCurrency(user.PreferredCurrencyId, ct) is Currency preferred ? preferred : DefaultCurrency.PLN;
    }

    // The latest rate on or before the range end from each currency to the target; null when none was published in the look-back window.
    // A minor quote unit (GBX, ZAC, ILA) has no rate of its own: it is a hundredth of its major currency, which is looked up once.
    private async Task<Dictionary<string, decimal?>> RatesTo(Currency target, IReadOnlyList<string> codes, DateTime end, CancellationToken ct)
    {
        Dictionary<string, decimal?> rates = [];
        if (codes.Count == 0) return rates;

        var targetCode = CodeOf(target.ShortName);
        Dictionary<string, Currency> known = [];
        await foreach (var currency in currencies.GetCurrencies(ct))
            if (CodeOf(currency.ShortName) is string knownCode)
                known.TryAdd(knownCode, currency);
        // A range that ends in the future still has rates up to today.
        var now = clock.UtcNow;
        var windowEnd = end > now ? now : end;
        // A minor target (GBX) is priced through its major currency too: GBP 1 is GBX 100 without a published GBP-to-GBX quote.
        var (targetMajor, targetMultiplier) = targetCode is null ? (null, 1m) : MajorOf(targetCode);
        var targetMajorCurrency = targetMajor is null || targetMajor == targetCode
            ? target
            : known.GetValueOrDefault(targetMajor) ?? new Currency(0, targetMajor, targetMajor);
        Dictionary<string, decimal?> majorRates = [];
        foreach (var code in codes)
        {
            if (code == targetCode)
            {
                rates[code] = 1m;
                continue;
            }

            var (major, multiplier) = MajorOf(code);
            if (!majorRates.TryGetValue(major, out var rate))
            {
                rate = major == targetMajor ? 1m : await LatestRate(known.GetValueOrDefault(major) ?? new Currency(0, major, major), targetMajorCurrency, windowEnd, ct);
                majorRates[major] = rate;
            }
            rates[code] = rate * multiplier / targetMultiplier;
        }
        return rates;
    }

    private static (string Major, decimal Multiplier) MajorOf(string code) =>
        DefaultCurrency.MinorQuoteUnits.TryGetValue(code, out var majorCode) ? (majorCode.ToUpperInvariant(), 0.01m) : (code, 1m);

    private async Task<decimal?> LatestRate(Currency from, Currency target, DateTime end, CancellationToken ct)
    {
        // A range ending in the first week of year 1 has no earlier days to look back to.
        var start = end - DateTime.MinValue < TimeSpan.FromDays(RateLookBackDays) ? DateTime.MinValue : end.AddDays(-RateLookBackDays);
        var window = await exchange.GetExchangeRateAsync(from, target, start, end, ct);
        return window.Where(day => day.Value is > 0m).OrderBy(day => day.Date).Select(day => day.Value).LastOrDefault();
    }
}