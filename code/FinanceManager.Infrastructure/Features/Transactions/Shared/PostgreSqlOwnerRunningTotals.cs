using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FinanceManager.Infrastructure.Features.Transactions.Shared;

internal static class PostgreSqlOwnerRunningTotals
{
    private const int _spanLimit = 256;

    internal enum Ledger
    {
        Cash,
        Bond
    }

    internal static async Task<IReadOnlyDictionary<long, OwnerRunningTotal>> After(
        DbContext context, Ledger ledger, int ownerId, IQueryable<OwnerRunningTotals.Row> ownerLedger,
        IReadOnlyCollection<long> entryIds, CancellationToken ct)
    {
        Dictionary<long, OwnerRunningTotal> totals = [];
        var ids = entryIds.Distinct().ToArray();
        if (ids.Length == 0) return totals;

        // These are the only interpolated identifiers. Every ledger value is a parameter.
        var (table, partition) = ledger switch
        {
            Ledger.Cash => ("CurrencyEntries", "CurrencyId"),
            Ledger.Bond => ("BondEntries", "BondDetailsId"),
            _ => throw new ArgumentOutOfRangeException(nameof(ledger))
        };
        var targets = await ownerLedger.Where(row => ids.Contains(row.EntryId))
            .Select(row => new { row.EntryId, row.PostingDate, row.PartitionId }).ToListAsync(ct);

        // Read the prefix and bounded span in one snapshot so a concurrent write cannot
        // move a row across the cutoff between the two reads. The prefix is unused on overflow.
        var spanSql = $$"""
            /* bounded history span */
            WITH span AS MATERIALIZED (
                SELECT "EntryId", "PostingDate", "ValueChange"
                FROM "{{table}}"
                WHERE "UserId" = @owner AND "{{partition}}" = @partition
                    AND ("PostingDate", "EntryId") >= (@oldestDate, @oldestId)
                    AND ("PostingDate", "EntryId") <= (@newestDate, @newestId)
                ORDER BY "PostingDate", "EntryId"
                LIMIT @take
            ),
            prefix AS MATERIALIZED (
                SELECT CASE WHEN (SELECT count(*) FROM span) < @take THEN (
                    SELECT COALESCE(SUM("ValueChange"), 0)
                    FROM "{{table}}"
                    WHERE "UserId" = @owner AND "{{partition}}" = @partition
                        AND ("PostingDate", "EntryId") < (@oldestDate, @oldestId)
                ) END AS "OpeningTotal"
            )
            SELECT span."EntryId", span."PostingDate", span."ValueChange", prefix."OpeningTotal"
            FROM span CROSS JOIN prefix
            ORDER BY span."PostingDate", span."EntryId"
            """;

        List<OverflowTarget> overflowingTargets = [];
        foreach (var group in targets.GroupBy(row => row.PartitionId))
        {
            var ordered = group.OrderBy(row => row.PostingDate).ThenBy(row => row.EntryId).ToArray();
            var oldest = ordered[0];
            var newest = ordered[^1];
            var span = await context.Database.SqlQueryRaw<SpanRow>(spanSql,
                    new NpgsqlParameter<int>("owner", ownerId),
                    new NpgsqlParameter<int>("partition", group.Key),
                    new NpgsqlParameter<DateTime>("oldestDate", oldest.PostingDate),
                    new NpgsqlParameter<long>("oldestId", oldest.EntryId),
                    new NpgsqlParameter<DateTime>("newestDate", newest.PostingDate),
                    new NpgsqlParameter<long>("newestId", newest.EntryId),
                    new NpgsqlParameter<int>("take", _spanLimit + 1))
                .ToListAsync(ct);
            if (span.Count > _spanLimit)
            {
                foreach (var target in ordered)
                    overflowingTargets.Add(new(target.EntryId, group.Key, oldest.PostingDate, oldest.EntryId, newest.PostingDate, newest.EntryId));
                continue;
            }

            var total = span.FirstOrDefault()?.OpeningTotal ?? 0m;
            var wanted = ordered.Select(row => row.EntryId).ToHashSet();
            foreach (var row in span)
            {
                total += row.ValueChange;
                if (wanted.Contains(row.EntryId))
                    totals[row.EntryId] = new(group.Key, row.PostingDate, row.ValueChange, total);
            }
        }

        if (overflowingTargets.Count > 0)
        {
            foreach (var row in await AggregateGaps(context, table, partition, ownerId, overflowingTargets, ct))
                totals.Add(row.EntryId, new(row.PartitionId, row.PostingDate, row.ValueChange, row.Total));
        }
        return totals;
    }

    private static Task<List<DatabaseTotal>> AggregateGaps(
        DbContext context, string table, string partition, int ownerId, List<OverflowTarget> targets, CancellationToken ct)
    {
        // Keep the original partition and span for each target, as the ordinary walk does. A target
        // that moved within those bounds still participates at its current position in the snapshot.
        // Each gap excludes the previous target and includes its own, so ledger rows contribute once.
        // The first target has no predecessor, so its lower bound includes the entire prefix.
        // For equal timestamps, constrain the index by date equality so each gap can seek by entry ID.
        var sql = $$"""
            /* history-probe window */
            WITH targets AS (
                SELECT e."EntryId", e."PostingDate", e."ValueChange", requested.partition_id,
                    LAG(e."PostingDate", 1, '-infinity'::timestamptz) OVER ordered_targets AS previous_date,
                    LAG(e."EntryId") OVER ordered_targets AS previous_id
                FROM unnest(@ids, @partitions, @oldestDates, @oldestIds, @newestDates, @newestIds)
                    AS requested(entry_id, partition_id, oldest_date, oldest_id, newest_date, newest_id)
                JOIN "{{table}}" AS e ON e."EntryId" = requested.entry_id AND e."{{partition}}" = requested.partition_id
                WHERE e."UserId" = @owner
                    AND (e."PostingDate", e."EntryId") >= (requested.oldest_date, requested.oldest_id)
                    AND (e."PostingDate", e."EntryId") <= (requested.newest_date, requested.newest_id)
                WINDOW ordered_targets AS (PARTITION BY requested.partition_id ORDER BY e."PostingDate", e."EntryId")
            ),
            deltas AS (
                SELECT t."EntryId", t."PostingDate", t."ValueChange", t.partition_id,
                    CASE WHEN t.previous_id IS NOT NULL AND t.previous_date = t."PostingDate" THEN (
                        SELECT SUM(e."ValueChange")
                        FROM "{{table}}" AS e
                        WHERE e."UserId" = @owner AND e."{{partition}}" = t.partition_id
                            AND e."PostingDate" = t."PostingDate"
                            AND e."EntryId" > t.previous_id AND e."EntryId" <= t."EntryId"
                    ) ELSE (
                        SELECT SUM(e."ValueChange")
                        FROM "{{table}}" AS e
                        WHERE e."UserId" = @owner AND e."{{partition}}" = t.partition_id
                            AND (e."PostingDate", e."EntryId") >= (t.previous_date, COALESCE(t.previous_id, '-9223372036854775808'::bigint))
                            AND (e."PostingDate", e."EntryId") <= (t."PostingDate", t."EntryId")
                            AND e."EntryId" IS DISTINCT FROM t.previous_id
                    ) END AS delta
                FROM targets AS t
            )
            SELECT "EntryId", partition_id AS "PartitionId", "PostingDate", "ValueChange", SUM(delta) OVER (
                PARTITION BY partition_id ORDER BY "PostingDate", "EntryId" ROWS UNBOUNDED PRECEDING) AS "Total"
            FROM deltas
            """;

        return context.Database.SqlQueryRaw<DatabaseTotal>(sql,
                new NpgsqlParameter<int>("owner", ownerId),
                new NpgsqlParameter<long[]>("ids", targets.Select(target => target.EntryId).ToArray()),
                new NpgsqlParameter<int[]>("partitions", targets.Select(target => target.PartitionId).ToArray()),
                new NpgsqlParameter<DateTime[]>("oldestDates", targets.Select(target => target.OldestDate).ToArray()),
                new NpgsqlParameter<long[]>("oldestIds", targets.Select(target => target.OldestId).ToArray()),
                new NpgsqlParameter<DateTime[]>("newestDates", targets.Select(target => target.NewestDate).ToArray()),
                new NpgsqlParameter<long[]>("newestIds", targets.Select(target => target.NewestId).ToArray()))
            .ToListAsync(ct);
    }

    private sealed record SpanRow(long EntryId, DateTime PostingDate, decimal ValueChange, decimal? OpeningTotal);
    private sealed record OverflowTarget(long EntryId, int PartitionId, DateTime OldestDate, long OldestId, DateTime NewestDate, long NewestId);
    private sealed record DatabaseTotal(long EntryId, int PartitionId, DateTime PostingDate, decimal ValueChange, decimal Total);
}