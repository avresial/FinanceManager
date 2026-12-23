using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.Labels.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FinanceManager.Application.Labels.RecurringTransactions;

public class RecurringTransactionDetectorService(
    ICashTransactionReader cashTransactionReader,
    IRecurringSubscriptionRepository subscriptionRepository,
    ICurrencyExchangeService currencyExchangeService,
    IExchangeRateRepository exchangeRateRepository,
    IDateTimeProvider dateTimeProvider) : IRecurringTransactionDetectorService
{
    public async Task<List<RecurringTransactionResult>> GetRecurringTransactions(
        int userId,
        CancellationToken cancellationToken = default)
    {
        var asOfDate = dateTimeProvider.TodayUtc;
        var candidates = await LoadCandidates(userId, asOfDate, cancellationToken);
        var expenses = await GetSubscriptions(userId, asOfDate, candidates, cancellationToken);
        var incomes = DetectPerCurrency(asOfDate, candidates, isIncome: true);

        return expenses
            .Concat(incomes)
            .Select(x => x.Result)
            .OrderByDescending(x => x.IsFlaggedForReview)
            .ThenBy(x => x.IsMuted || x.IsCancelled)
            .ThenBy(x => x.NextExpectedChargeDate)
            .ToList();
    }

    public async Task<List<RecurringTransactionResult>> GetRecurringTransactions(
        int userId,
        Currency targetCurrency,
        bool includeIncome = true,
        CancellationToken cancellationToken = default)
    {
        var results = await GetRecurringTransactions(userId, cancellationToken);
        if (!includeIncome) results.RemoveAll(x => x.IsIncome);
        await RecurringAmountConverter.ConvertAsync(
            results, targetCurrency, dateTimeProvider.TodayUtc, currencyExchangeService, exchangeRateRepository, cancellationToken);
        return results;
    }

    /// <summary>The reported expense series with the state of their stored subscriptions; new ones are stored.</summary>
    private async Task<List<RecurringPattern>> GetSubscriptions(
        int userId,
        DateTime asOfDate,
        IReadOnlyList<RecurringCashCandidate> candidates,
        CancellationToken cancellationToken)
    {
        var matched = await MatchSubscriptions(userId, asOfDate, candidates, cancellationToken);
        var added = new List<RecurringSubscription>();

        foreach (var (pattern, stored) in matched)
        {
            var result = pattern.Result;
            var subscription = stored;
            if (subscription is null)
            {
                subscription = new RecurringSubscription
                {
                    Id = result.PatternId,
                    UserId = userId,
                    IsMuted = result.IsMuted,
                    IsCancelled = result.IsCancelled,
                    IsFlaggedForReview = result.IsFlaggedForReview
                };
                added.Add(subscription);
            }

            subscription.MerchantKey = pattern.MerchantKey;
            subscription.Currency = result.Currency.Length == 0 ? null : result.Currency;
            subscription.Name = result.Name;
            subscription.ReferenceAmount = pattern.ReferenceAmount;
        }

        await subscriptionRepository.Save(added, cancellationToken);
        return matched.Select(x => x.Pattern).ToList();
    }

    /// <summary>
    /// The reported expense series, each given the id and state of its subscription, and the stored row it keeps, if any.
    /// Changes no row.
    /// </summary>
    private async Task<List<(RecurringPattern Pattern, RecurringSubscription? Stored)>> MatchSubscriptions(
        int userId,
        DateTime asOfDate,
        IReadOnlyList<RecurringCashCandidate> candidates,
        CancellationToken cancellationToken)
    {
        // Longest-running first: that series keeps a subscription saved before currencies were told apart.
        var detected = DetectPerCurrency(asOfDate, candidates, isIncome: false)
            .Where(x => x.HasEnoughEvidence)
            .OrderBy(x => x.Result.Charges[0].Date)
            .ToList();

        var saved = (await subscriptionRepository.GetAll(userId, cancellationToken)).Select(SavedSubscription.From).ToList();
        // Subscriptions saved without an amount were saved when every currency was analysed together.
        var allSeries = new Lazy<IReadOnlyList<RecurringPattern>>(() => Detect(asOfDate, candidates, isIncome: false));
        var usedIds = saved.Select(x => x.Row.Id).ToHashSet();
        var matched = new HashSet<(Guid Id, string Currency)>();
        var kept = new HashSet<Guid>();
        var results = new List<(RecurringPattern Pattern, RecurringSubscription? Stored)>();

        foreach (var pattern in detected)
        {
            var result = pattern.Result;
            var match = SavedSubscription.FindFor(
                pattern,
                saved.Where(x => (x.Currency is null || x.Currency == result.Currency) && !matched.Contains((x.Row.Id, result.Currency))),
                () => allSeries.Value)?.Row;
            if (match is not null)
            {
                matched.Add((match.Id, result.Currency));
                result.IsMuted = match.IsMuted;
                result.IsCancelled = match.IsCancelled;
                result.IsFlaggedForReview = match.IsFlaggedForReview;
            }

            // A subscription saved without a currency may have covered payments in several. The first series keeps it and
            // every other one starts from its state, so nothing muted or cancelled comes back.
            var stored = match is not null && kept.Add(match.Id) ? match : null;
            result.PatternId = stored?.Id ?? CreateUnusedId(userId, pattern, usedIds);
            results.Add((pattern, stored));
        }

        return results;
    }

    public async Task<List<RecurringCashFlow>> GetRecurringCashFlows(
        int userId,
        DateTime asOfDate,
        CancellationToken cancellationToken = default)
    {
        // The same series and states as on the Subscriptions page; each amount stays in its own currency.
        var candidates = await LoadCandidates(userId, asOfDate, cancellationToken);
        var expenses = (await MatchSubscriptions(userId, asOfDate, candidates, cancellationToken))
            .Select(x => x.Pattern.Result)
            .OrderByDescending(x => x.IsFlaggedForReview)
            .ThenBy(x => x.IsMuted || x.IsCancelled);
        var incomes = DetectPerCurrency(asOfDate, candidates, isIncome: true);

        return expenses
            .Select(expense => new RecurringCashFlow
            {
                Name = expense.Name,
                MonthlyAmount = -expense.MonthlyCost,
                OccurrenceAmount = -expense.LastAmount,
                Currency = expense.Currency,
                Cadence = expense.Cadence,
                NextExpectedDate = expense.NextExpectedChargeDate,
                PatternId = expense.PatternId,
                IsMuted = expense.IsMuted,
                IsCancelled = expense.IsCancelled
            })
            .Concat(incomes.Select(income => new RecurringCashFlow
            {
                Name = income.Result.Name,
                MonthlyAmount = income.Result.MonthlyCost,
                OccurrenceAmount = income.Result.LastAmount,
                Currency = income.Result.Currency,
                Cadence = income.Result.Cadence,
                NextExpectedDate = income.Result.NextExpectedChargeDate,
                PatternId = CreatePatternId(userId, income.MerchantKey, income.ReferenceAmount)
            }))
            .OrderBy(flow => flow.NextExpectedDate)
            .ThenBy(flow => flow.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<bool> UpdateSubscription(
        int userId,
        Guid patternId,
        UpdateRecurringSubscription command,
        CancellationToken cancellationToken = default) =>
        subscriptionRepository.Update(userId, patternId, command, cancellationToken);

    // One read serves both the expense and the income pass; the recurrence analysis itself lives in RecurringPatternDetector.
    private Task<IReadOnlyList<RecurringCashCandidate>> LoadCandidates(int userId, DateTime today, CancellationToken cancellationToken) =>
        cashTransactionReader.GetRecurringCandidates(userId, today.AddMonths(-25), today.AddDays(1), cancellationToken);

    // Payments in different currencies are never one series, however similar their merchants and amounts are.
    private static List<RecurringPattern> DetectPerCurrency(DateTime today, IReadOnlyList<RecurringCashCandidate> candidates, bool isIncome) =>
        candidates
            .GroupBy(x => x.Currency?.Trim().ToUpperInvariant() ?? string.Empty)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .SelectMany(group => Detect(today, group, isIncome, group.Key))
            .ToList();

    private static List<RecurringPattern> Detect(DateTime today, IEnumerable<RecurringCashCandidate> candidates, bool isIncome, string currency = "")
    {
        var rawEntries = new List<RecurringEntry>();
        foreach (var candidate in candidates)
        {
            if (isIncome ? candidate.ValueChange <= 0 : candidate.ValueChange >= 0)
                continue;

            var merchant = string.IsNullOrWhiteSpace(candidate.ContractorDetails)
                ? candidate.Description
                : candidate.ContractorDetails;
            if (string.IsNullOrWhiteSpace(merchant)) continue;

            rawEntries.Add(new(
                merchant.Trim(),
                candidate.PostingDate,
                Math.Abs(candidate.ValueChange),
                candidate.EntryId));
        }

        return RecurringPatternDetector.DetectCandidates(rawEntries, today, isIncome, currency);
    }

    // The same merchant and amount in a second currency needs its own id; every other id stays as it always was.
    private static Guid CreateUnusedId(int userId, RecurringPattern pattern, HashSet<Guid> usedIds)
    {
        var id = CreatePatternId(userId, pattern.MerchantKey, pattern.ReferenceAmount);
        if (usedIds.Add(id)) return id;

        id = CreatePatternId(userId, pattern.MerchantKey, pattern.ReferenceAmount, pattern.Result.Currency);
        usedIds.Add(id);
        return id;
    }

    private static Guid CreatePatternId(int userId, string merchantKey, decimal referenceAmount, string? currency = null)
    {
        var amountKey = referenceAmount.ToString("F2", CultureInfo.InvariantCulture);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(currency is null
            ? $"{userId}:{merchantKey}:{amountKey}"
            : $"{userId}:{merchantKey}:{amountKey}:{currency}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}