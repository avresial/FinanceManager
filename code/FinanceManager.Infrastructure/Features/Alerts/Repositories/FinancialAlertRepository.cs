using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Alerts.Models;
using FinanceManager.Domain.Alerts.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Alerts.Repositories;

internal sealed class FinancialAlertRepository(AppDbContext context) : IFinancialAlertRepository
{
    private const int _matchingTransactionLimit = 5;

    // Guest accounts run on the in-memory provider, which cannot compare and save in one step. Alerts are saved rarely and
    // quickly, so one lock for all guests is enough.
    private static readonly SemaphoreSlim _inMemorySave = new(1, 1);

    public async Task<IReadOnlyList<FinancialAlert>> GetAlertsByUserId(
        int userId,
        CancellationToken cancellationToken = default) =>
        await context.FinancialAlerts
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public Task<FinancialAlert?> GetById(
        int userId,
        Guid alertId,
        CancellationToken cancellationToken = default) =>
        context.FinancialAlerts
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Id == alertId, cancellationToken);

    public async Task<FinancialAlert> Add(
        FinancialAlert alert,
        CancellationToken cancellationToken = default)
    {
        context.FinancialAlerts.Add(alert);
        await context.SaveChangesAsync(cancellationToken);
        return alert;
    }

    public async Task Update(
        FinancialAlert alert,
        CancellationToken cancellationToken = default)
    {
        context.FinancialAlerts.Update(alert);
        if (context.Database.IsRelational())
        {
            await context.SaveChangesAsync(cancellationToken);
            return;
        }

        await _inMemorySave.WaitAsync(cancellationToken);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _inMemorySave.Release();
        }
    }

    public async Task<bool> TrySaveTriggerState(
        FinancialAlert alert,
        AlertTriggerState evaluated,
        CancellationToken cancellationToken = default)
    {
        // What this scope loaded before is outdated after the save below; a later edit would read it and write it back as a whole.
        foreach (var tracked in context.ChangeTracker.Entries<FinancialAlert>().Where(x => x.Entity.Id == alert.Id).ToList())
            tracked.State = EntityState.Detached;

        if (context.Database.IsRelational())
            return await context.FinancialAlerts
                .Where(x => x.Id == alert.Id
                    && x.UserId == alert.UserId
                    && x.LastStatus == evaluated.Status
                    && x.LastTriggeredConditionFingerprint == evaluated.ConditionFingerprint
                    && x.UpdatedAt == evaluated.UpdatedAt)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.LastStatus, alert.LastStatus)
                    .SetProperty(x => x.LastTriggeredAt, alert.LastTriggeredAt)
                    .SetProperty(x => x.LastTriggeredValue, alert.LastTriggeredValue)
                    .SetProperty(x => x.LastTriggeredConditionFingerprint, alert.LastTriggeredConditionFingerprint)
                    .SetProperty(x => x.UpdatedAt, alert.UpdatedAt), cancellationToken) > 0;

        await _inMemorySave.WaitAsync(cancellationToken);
        try
        {
            return await TrySaveTriggerStateInMemory(alert, evaluated, cancellationToken);
        }
        finally
        {
            _inMemorySave.Release();
        }
    }

    private async Task<bool> TrySaveTriggerStateInMemory(FinancialAlert alert, AlertTriggerState evaluated, CancellationToken cancellationToken)
    {
        var stored = await context.FinancialAlerts.SingleOrDefaultAsync(x => x.UserId == alert.UserId && x.Id == alert.Id, cancellationToken);
        if (stored is null) return false;
        await context.Entry(stored).ReloadAsync(cancellationToken);
        if (stored.GetTriggerState() != evaluated) return false;

        stored.LastStatus = alert.LastStatus;
        stored.LastTriggeredAt = alert.LastTriggeredAt;
        stored.LastTriggeredValue = alert.LastTriggeredValue;
        stored.LastTriggeredConditionFingerprint = alert.LastTriggeredConditionFingerprint;
        stored.UpdatedAt = alert.UpdatedAt;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> Delete(
        int userId,
        Guid alertId,
        CancellationToken cancellationToken = default)
    {
        var alert = await context.FinancialAlerts
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Id == alertId, cancellationToken);
        if (alert is null)
            return false;

        context.FinancialAlerts.Remove(alert);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyDictionary<Guid, FinancialAlertEvaluationData>> GetAllTimeEvaluationData(
        int userId,
        IReadOnlyCollection<FinancialAlert> alerts,
        DateTime endDate,
        CancellationToken cancellationToken = default,
        bool includeAllMatchingTransactions = false)
    {
        if (alerts.Count == 0)
            return new Dictionary<Guid, FinancialAlertEvaluationData>();

        var result = alerts.ToDictionary(
            alert => alert.Id,
            _ => new FinancialAlertEvaluationData(0m, 0, null));
        IQueryable<AlertEvaluationAggregateRow>? aggregateQuery = null;
        IQueryable<AlertEvaluationAggregateRow>? matchingQuery = null;

        foreach (var alert in alerts)
        {
            var entries = GetUserEntries(userId, endDate);
            IQueryable<AlertEvaluationAggregateRow>? alertQuery = alert.AlertType switch
            {
                AlertType.CategorySpending => BuildCategoryAggregate(entries, alert),
                AlertType.MerchantSpending => BuildMerchantAggregate(entries, alert),
                AlertType.LargeTransaction => BuildLargeTransactionAggregate(entries, alert),
                _ => null
            };

            if (alertQuery is not null)
            {
                aggregateQuery = aggregateQuery is null ? alertQuery : aggregateQuery.Concat(alertQuery);
                var alertMatchingQuery = BuildMatchingTransactionRows(entries, alert, includeAllMatchingTransactions);
                matchingQuery = matchingQuery is null ? alertMatchingQuery : matchingQuery.Concat(alertMatchingQuery);
            }
        }

        if (aggregateQuery is null)
            return result;

        var evaluationQuery = matchingQuery is null
            ? aggregateQuery
            : aggregateQuery.Concat(matchingQuery);
        var matchingTransactions = new Dictionary<Guid, List<CashLogEntry>>();
        foreach (var row in await evaluationQuery.ToListAsync(cancellationToken))
        {
            if (row.MatchingEntryId is long)
            {
                matchingTransactions.TryAdd(row.AlertId, []);
                matchingTransactions[row.AlertId].Add(row.ToMatchingTransaction());
                continue;
            }

            result[row.AlertId] = row.ToEvaluationData();
        }

        foreach (var (alertId, entries) in matchingTransactions)
        {
            result[alertId] = result[alertId] with
            {
                MatchingTransactions = entries
                    .OrderByDescending(entry => -entry.ValueChange)
                    .ThenByDescending(entry => entry.PostingDate)
                    .ThenByDescending(entry => entry.EntryId)
                    .ToList()
            };
        }

        return result;
    }

    private IQueryable<CashEntry> GetUserEntries(int userId, DateTime endDate) =>
        context.CurrencyEntries
            .AsNoTracking()
            .Where(entry => entry.UserId == userId && entry.PostingDate <= endDate);

    private static IQueryable<CashEntry> InCurrency(IQueryable<CashEntry> entries, FinancialAlert alert) =>
        alert.CurrencyId is int currencyId
            ? entries.Where(entry => entry.CurrencyId == currencyId)
            : entries.Where(_ => false);

    private static IQueryable<CashEntry> BuildMatchingEntries(
        IQueryable<CashEntry> entries,
        FinancialAlert alert) => alert.AlertType switch
        {
            AlertType.CategorySpending => BuildCategoryEntries(entries, alert),
            AlertType.MerchantSpending => BuildMerchantEntries(entries, alert),
            AlertType.LargeTransaction => BuildLargeTransactionEntries(entries, alert),
            _ => entries.Where(_ => false)
        };

    private static IQueryable<AlertEvaluationAggregateRow> BuildMatchingTransactionRows(
        IQueryable<CashEntry> entries,
        FinancialAlert alert,
        bool includeAllMatchingTransactions)
    {
        IQueryable<CashEntry> matchingEntries = BuildMatchingEntries(entries, alert)
            .OrderByDescending(entry => -entry.ValueChange)
            .ThenByDescending(entry => entry.PostingDate)
            .ThenByDescending(entry => entry.EntryId);

        if (!includeAllMatchingTransactions)
            matchingEntries = matchingEntries.Take(_matchingTransactionLimit);

        return matchingEntries.Select(entry => new AlertEvaluationAggregateRow
        {
            AlertId = alert.Id,
            TotalSpend = 0m,
            TransactionCount = 0,
            LargestCurrencyId = null,
            LargestEntryId = null,
            LargestPostingDate = null,
            LargestValueChange = null,
            LargestDescription = null,
            LargestContractorDetails = null,
            MatchingCurrencyId = entry.CurrencyId,
            MatchingEntryId = entry.EntryId,
            MatchingPostingDate = entry.PostingDate,
            MatchingValueChange = entry.ValueChange,
            MatchingDescription = entry.Description,
            MatchingContractorDetails = entry.ContractorDetails
        });
    }

    private static IQueryable<CashEntry> BuildCategoryEntries(
        IQueryable<CashEntry> entries,
        FinancialAlert alert)
    {
        entries = InCurrency(entries, alert).Where(entry => entry.ValueChange < 0);

        if (alert.LabelId is int labelId)
        {
            entries = entries.Where(entry => entry.Labels.Any(label => label.Id == labelId));
        }
        else if (!string.IsNullOrWhiteSpace(alert.LabelName))
        {
            var labelName = alert.LabelName.Trim().ToLowerInvariant();
            entries = entries.Where(entry => entry.Labels.Any(label => label.Name.ToLower() == labelName));
        }
        else
        {
            entries = entries.Where(entry => entry.Labels.Any());
        }

        return entries;
    }

    private static IQueryable<CashEntry> BuildMerchantEntries(
        IQueryable<CashEntry> entries,
        FinancialAlert alert)
    {
        entries = InCurrency(entries, alert).Where(entry => entry.ValueChange < 0);

        var merchantName = alert.MerchantName?.Trim().ToLowerInvariant() ?? string.Empty;
        if (merchantName.Length > 0)
        {
            entries = entries.Where(entry =>
                entry.Description.ToLower().Contains(merchantName)
                || (entry.ContractorDetails != null && entry.ContractorDetails.ToLower().Contains(merchantName)));
        }

        return entries;
    }

    private static IQueryable<CashEntry> BuildLargeTransactionEntries(
        IQueryable<CashEntry> entries,
        FinancialAlert alert)
    {
        entries = InCurrency(entries, alert);
        if (alert.CreatedAt != default)
            entries = entries.Where(entry => entry.PostingDate >= alert.CreatedAt.Date);

        entries = entries.Where(entry => entry.ValueChange < 0);
        var threshold = alert.Threshold;
        return alert.ComparisonOperator switch
        {
            AlertComparisonOperator.GreaterThan => entries.Where(entry => -entry.ValueChange > threshold),
            AlertComparisonOperator.GreaterThanOrEqual => entries.Where(entry => -entry.ValueChange >= threshold),
            AlertComparisonOperator.LessThan => entries.Where(entry => -entry.ValueChange < threshold),
            AlertComparisonOperator.LessThanOrEqual => entries.Where(entry => -entry.ValueChange <= threshold),
            AlertComparisonOperator.Equal => entries.Where(entry => -entry.ValueChange == threshold),
            AlertComparisonOperator.NotEqual => entries.Where(entry => -entry.ValueChange != threshold),
            _ => entries.Where(_ => false)
        };
    }

    private static IQueryable<AlertEvaluationAggregateRow> BuildCategoryAggregate(
        IQueryable<CashEntry> entries,
        FinancialAlert alert)
    {
        entries = BuildCategoryEntries(entries, alert);

        return entries
            .GroupBy(_ => 1)
            .Select(group => new AlertEvaluationAggregateRow
            {
                AlertId = alert.Id,
                TotalSpend = group.Sum(entry => -entry.ValueChange),
                TransactionCount = group.Count(),
                LargestCurrencyId = null,
                LargestEntryId = null,
                LargestPostingDate = null,
                LargestValueChange = null,
                LargestDescription = null,
                LargestContractorDetails = null,
                MatchingCurrencyId = null,
                MatchingEntryId = null,
                MatchingPostingDate = null,
                MatchingValueChange = null,
                MatchingDescription = null,
                MatchingContractorDetails = null
            });
    }

    private static IQueryable<AlertEvaluationAggregateRow> BuildMerchantAggregate(
        IQueryable<CashEntry> entries,
        FinancialAlert alert)
    {
        entries = BuildMerchantEntries(entries, alert);

        return entries
            .GroupBy(_ => 1)
            .Select(group => new AlertEvaluationAggregateRow
            {
                AlertId = alert.Id,
                TotalSpend = group.Sum(entry => -entry.ValueChange),
                TransactionCount = group.Count(),
                LargestCurrencyId = null,
                LargestEntryId = null,
                LargestPostingDate = null,
                LargestValueChange = null,
                LargestDescription = null,
                LargestContractorDetails = null,
                MatchingCurrencyId = null,
                MatchingEntryId = null,
                MatchingPostingDate = null,
                MatchingValueChange = null,
                MatchingDescription = null,
                MatchingContractorDetails = null
            });
    }

    private static IQueryable<AlertEvaluationAggregateRow> BuildLargeTransactionAggregate(
        IQueryable<CashEntry> entries,
        FinancialAlert alert)
    {
        entries = BuildLargeTransactionEntries(entries, alert);

        return entries
            .OrderByDescending(entry => -entry.ValueChange)
            .ThenByDescending(entry => entry.PostingDate)
            .ThenByDescending(entry => entry.EntryId)
            .Select(entry => new AlertEvaluationAggregateRow
            {
                AlertId = alert.Id,
                TotalSpend = 0m,
                TransactionCount = entries.Count(),
                LargestCurrencyId = entry.CurrencyId,
                LargestEntryId = entry.EntryId,
                LargestPostingDate = entry.PostingDate,
                LargestValueChange = entry.ValueChange,
                LargestDescription = entry.Description,
                LargestContractorDetails = entry.ContractorDetails,
                MatchingCurrencyId = null,
                MatchingEntryId = null,
                MatchingPostingDate = null,
                MatchingValueChange = null,
                MatchingDescription = null,
                MatchingContractorDetails = null
            })
            .Take(1);
    }

    private sealed class AlertEvaluationAggregateRow
    {
        public Guid AlertId { get; init; }
        public decimal TotalSpend { get; init; }
        public int TransactionCount { get; init; }
        public int? LargestCurrencyId { get; init; }
        public long? LargestEntryId { get; init; }
        public DateTime? LargestPostingDate { get; init; }
        public decimal? LargestValueChange { get; init; }
        public string? LargestDescription { get; init; }
        public string? LargestContractorDetails { get; init; }
        public int? MatchingCurrencyId { get; init; }
        public long? MatchingEntryId { get; init; }
        public DateTime? MatchingPostingDate { get; init; }
        public decimal? MatchingValueChange { get; init; }
        public string? MatchingDescription { get; init; }
        public string? MatchingContractorDetails { get; init; }

        public FinancialAlertEvaluationData ToEvaluationData()
        {
            CashLogEntry? largestTransaction = null;
            if (LargestCurrencyId is int currencyId
                && LargestEntryId is long entryId
                && LargestPostingDate is DateTime postingDate
                && LargestValueChange is decimal valueChange)
            {
                largestTransaction = ToLogEntry(entryId, postingDate, valueChange, LargestDescription, currencyId, LargestContractorDetails);
            }

            return new FinancialAlertEvaluationData(TotalSpend, TransactionCount, largestTransaction);
        }

        public CashLogEntry ToMatchingTransaction()
        {
            if (MatchingCurrencyId is not int currencyId
                || MatchingEntryId is not long entryId
                || MatchingPostingDate is not DateTime postingDate
                || MatchingValueChange is not decimal valueChange)
            {
                throw new InvalidOperationException("A matching transaction row is incomplete.");
            }

            return ToLogEntry(entryId, postingDate, valueChange, MatchingDescription, currencyId, MatchingContractorDetails);
        }

        // The currency code stays null so the whole evaluation remains one SQL command; the evaluators resolve it from the snapshot.
        private static CashLogEntry ToLogEntry(long entryId, DateTime postingDate, decimal valueChange, string? description, int currencyId, string? contractorDetails) =>
            new(entryId, postingDate, valueChange, description ?? string.Empty, currencyId, null, contractorDetails, Array.Empty<FinancialLabel>());
    }
}