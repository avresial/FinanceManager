using FinanceManager.Application.MoneyFlow;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Portfolio.Dividends;

public sealed class DividendPaymentService(IDividendPaymentRepository payments,
    ICurrencyRepository currencies, IUserRepository users, MoneyFlowRateCache rates,
    TimeProvider clock, ILogger<DividendPaymentService> logger)
{
    public async Task<DividendPaymentPage> GetHistory(int userId, int page, int pageSize, CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 50 || page > int.MaxValue / pageSize)
            throw new ArgumentException("Page must be positive and page size must be between 1 and 50.");
        var history = await payments.GetHistory(userId, page, pageSize, ct);
        return page == 1 ? history with { YearTotal = await GetYearTotal(userId, ct) } : history;
    }

    private async Task<DividendYearTotal> GetYearTotal(int userId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var first = new DateOnly(today.Year, 1, 1);
        var days = await payments.GetDailyTotals(userId, first, today, ct);
        var user = await users.GetUser(userId);
        var target = user is null ? null : await currencies.GetCurrency(user.PreferredCurrencyId, ct);
        if (target is null) return new(today.Year, 0m, null, days.Sum(x => x.Count));

        // The lead-in lets the last rate of December price payments made before the first rate of January.
        var period = new RateCalculationPeriod(first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var (to, targetScale) = MoneyFlowConversion.ToMajor(target);
        decimal total = 0;
        var excluded = 0;
        foreach (var group in days.GroupBy(x => x.Currency, StringComparer.OrdinalIgnoreCase))
        {
            var currency = await currencies.GetByCode(group.Key, ct);
            if (currency is null)
            {
                excluded += group.Sum(x => x.Count);
                continue;
            }

            var (from, scale) = MoneyFlowConversion.ToMajor(currency);
            Dictionary<DateTime, decimal> series;
            try
            {
                // A later quote cannot price an earlier payment. Carry only previously known rates.
                series = await rates.GetAsync(from, to, period.FxStart, period.End, ct, fillBeforeFirstRate: false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Dividend rates unavailable for {Currency} to {Target}", group.Key, to.ShortName);
                excluded += group.Sum(x => x.Count);
                continue;
            }

            foreach (var day in group)
            {
                if (series.TryGetValue(day.Date.ToDateTime(TimeOnly.MinValue), out var rate))
                    total += day.Amount * rate * scale / targetScale;
                else excluded += day.Count;
            }
        }
        return new(today.Year, total, target.ShortName, excluded);
    }

    private static void RequirePayment(DividendPayment payment, int userId)
    {
        if (payment.UserId != userId) throw new KeyNotFoundException("Dividend payment not found.");
    }

    public async Task<IReadOnlyList<DividendHoldingOption>> GetHoldings(int userId, CancellationToken ct = default)
    {
        return await payments.GetHoldings(userId, ct);
    }

    public async Task<long> Save(int userId, long? id, DividendPaymentRequest request, CancellationToken ct = default)
    {
        var payment = id.HasValue ? await payments.Get(id.Value, ct) ?? throw new KeyNotFoundException("Dividend payment not found.") : null;
        if (payment is not null) RequirePayment(payment, userId);
        if (request.PaymentDate == default || request.PaymentDate > DateOnly.FromDateTime(DateTime.UtcNow))
            throw new ArgumentException("Choose a historical payment date, up to today.");
        if (request.Amount <= 0 || request.Amount >= 10000000000m || decimal.Round(request.Amount, 8) != request.Amount)
            throw new ArgumentException("Cash received must be positive, below 10 billion, and have at most eight decimal places.");
        var currency = request.Currency?.Trim().ToUpperInvariant();
        if (currency?.Length != 3 || await currencies.GetByCode(currency, ct) is null)
            throw new ArgumentException("Choose a supported payout currency.");
        if (request.Notes?.Length > 512) throw new ArgumentException("Notes must be 512 characters or fewer.");
        // Historical records remain editable after their original trades have been removed.
        if (request.AssetListingId <= 0 || (payment?.AssetListingId != request.AssetListingId
            && !await payments.HasHolding(userId, request.AssetListingId, ct)))
            throw new ArgumentException("Choose a holding associated with your investments.");
        var now = DateTimeOffset.UtcNow;
        var isNew = payment is null;
        payment ??= new DividendPayment { UserId = userId, CreatedAt = now };
        payment.AssetListingId = request.AssetListingId;
        payment.PaymentDate = request.PaymentDate;
        payment.Amount = request.Amount;
        payment.Currency = currency;
        payment.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        payment.UpdatedAt = now;
        if (isNew) await payments.Add(payment, ct);
        else await payments.Save(ct);
        return payment.Id;
    }

    public async Task Delete(int userId, long id, CancellationToken ct = default)
    {
        var payment = await payments.Get(id, ct) ?? throw new KeyNotFoundException("Dividend payment not found.");
        RequirePayment(payment, userId);
        await payments.Delete(payment, ct);
    }
}