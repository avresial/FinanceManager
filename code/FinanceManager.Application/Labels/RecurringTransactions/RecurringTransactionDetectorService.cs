using FinanceManager.Domain.Currencies.Entities;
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
        CancellationToken cancellationToken = default)
    {
        var results = await GetRecurringTransactions(userId, cancellationToken);
        await RecurringAmountConverter.ConvertAsync(
            results, targetCurrency, dateTimeProvider.TodayUtc, currencyExchangeService, cancellationToken);
        return results;
    }

    /// <summary>The reported expense series, matched to their stored subscriptions; new ones are stored.</summary>
    private async Task<List<RecurringPattern>> GetSubscriptions(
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
        var added = new List<RecurringSubscription>();
        var matched = new HashSet<(Guid Id, string Currency)>();
        var kept = new HashSet<Guid>();

        foreach (var pattern in detected)
        {
            var currency = pattern.Result.Currency;
            var match = SavedSubscription.FindFor(
                pattern,
                saved.Where(x => (x.Key.Currency is null || x.Key.Currency == currency) && !matched.Contains((x.Row.Id, currency))),
                () => allSeries.Value);
            if (match is not null) matched.Add((match.Row.Id, currency));

            // A subscription saved without a currency may have covered payments in several. The first series keeps it and
            // every other one starts from its state, so nothing muted or cancelled comes back.
            var subscription = match is not null && kept.Add(match.Row.Id) ? match.Row : null;
            if (subscription is null)
            {
                subscription = new RecurringSubscription
                {
                    Id = CreateUnusedId(userId, pattern, usedIds),
                    UserId = userId,
                    IsMuted = match?.Row.IsMuted ?? false,
                    IsCancelled = match?.Row.IsCancelled ?? false,
                    IsFlaggedForReview = match?.Row.IsFlaggedForReview ?? false
                };
                added.Add(subscription);
            }

            subscription.MerchantKey = new SubscriptionKey(pattern.MerchantKey, currency).ToString();
            subscription.Name = pattern.Result.Name;
            subscription.ReferenceAmount = pattern.ReferenceAmount;
            CopyState(subscription, pattern.Result);
        }

        await subscriptionRepository.Save(added, cancellationToken);
        return detected;
    }

    public async Task<List<RecurringCashFlow>> GetRecurringCashFlows(
        int userId,
        DateTime asOfDate,
        CancellationToken cancellationToken = default)
    {
        // The forecast sums every currency as one, so its series are detected the same way, across currencies.
        var candidates = await LoadCandidates(userId, asOfDate, cancellationToken);
        var expenses = await GetForecastExpenses(userId, asOfDate, candidates, cancellationToken);
        var incomes = Detect(asOfDate, candidates, isIncome: true);

        return expenses
            .Select(expense => new RecurringCashFlow
            {
                Name = expense.Name,
                MonthlyAmount = -expense.MonthlyCost,
                OccurrenceAmount = -expense.LastAmount,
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
                Cadence = income.Result.Cadence,
                NextExpectedDate = income.Result.NextExpectedChargeDate,
                PatternId = CreatePatternId(userId, income.MerchantKey, income.ReferenceAmount)
            }))
            .OrderBy(flow => flow.NextExpectedDate)
            .ThenBy(flow => flow.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The reported expense series across currencies with the state of their stored subscriptions; stores nothing.</summary>
    private async Task<List<RecurringTransactionResult>> GetForecastExpenses(
        int userId,
        DateTime asOfDate,
        IReadOnlyList<RecurringCashCandidate> candidates,
        CancellationToken cancellationToken)
    {
        var series = Detect(asOfDate, candidates, isIncome: false);
        // One series here can be stored once per currency. It is left out only when every one of them is muted or cancelled.
        var saved = (await subscriptionRepository.GetAll(userId, cancellationToken))
            .Select(SavedSubscription.From)
            .GroupBy(x => (x.Key.Merchant, x.ReferenceAmount))
            .Select(group => group.MinBy(x => x.Row.IsMuted || x.Row.IsCancelled)!)
            .ToList();
        var results = new List<RecurringTransactionResult>();

        foreach (var pattern in series.Where(x => x.HasEnoughEvidence))
        {
            if (SavedSubscription.FindFor(pattern, saved, () => series) is SavedSubscription match)
            {
                saved.Remove(match);
                CopyState(match.Row, pattern.Result);
            }
            else
            {
                pattern.Result.PatternId = CreatePatternId(userId, pattern.MerchantKey, pattern.ReferenceAmount);
            }

            results.Add(pattern.Result);
        }

        return results
            .OrderByDescending(x => x.IsFlaggedForReview)
            .ThenBy(x => x.IsMuted || x.IsCancelled)
            .ThenBy(x => x.NextExpectedChargeDate)
            .ToList();
    }

    public Task<bool> UpdateSubscription(
        int userId,
        Guid patternId,
        UpdateRecurringSubscription command,
        CancellationToken cancellationToken = default) =>
        subscriptionRepository.Update(userId, patternId, command, cancellationToken);

    private static void CopyState(RecurringSubscription subscription, RecurringTransactionResult result)
    {
        result.PatternId = subscription.Id;
        result.IsMuted = subscription.IsMuted;
        result.IsCancelled = subscription.IsCancelled;
        result.IsFlaggedForReview = subscription.IsFlaggedForReview;
    }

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

        id = CreatePatternId(userId, new SubscriptionKey(pattern.MerchantKey, pattern.Result.Currency).ToString(), pattern.ReferenceAmount);
        usedIds.Add(id);
        return id;
    }

    private static Guid CreatePatternId(int userId, string merchantKey, decimal referenceAmount)
    {
        var amountKey = referenceAmount.ToString("F2", CultureInfo.InvariantCulture);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}:{merchantKey}:{amountKey}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}