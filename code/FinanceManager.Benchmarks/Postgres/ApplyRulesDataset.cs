using FinanceManager.Benchmarks.Configuration;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.TransactionRules.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>
/// Generated cash history, labels, rules and alerts of one owner. Everything is synthetic and seeded with a fixed random
/// seed. A pristine copy is kept in the database, so every run starts from the same rows.
/// </summary>
internal sealed class ApplyRulesDataset(PostgresContainer server)
{
    private const int _merchants = 40;
    private const double _entriesPerDay = 2.7;
    private const int _currencyId = 0;

    // Tables a run changes, children last.
    private static readonly string[] _tables = ["CurrencyEntries", "FinancialAlerts", "CurrencyAccountEntryFinancialLabel"];

    /// <param name="context">Context on an empty, migrated database.</param>
    /// <param name="entryCount">Entries in the owner's history.</param>
    /// <param name="matchingPercent">Share of the merchants, and so roughly of the entries, that a rule changes.</param>
    public async Task Create(AppDbContext context, int entryCount, int matchingPercent)
    {
        await server.Execute("""TRUNCATE "Users", "FinancialLabels", "TransactionRules", "CurrencyEntries", "FinancialAlerts" CASCADE""");
        context.ChangeTracker.Clear();

        context.Users.Add(new UserDto
        {
            Id = BenchmarkOptions.UserId,
            Login = BenchmarkOptions.UserName,
            Password = "unused",
            CreationDate = DateTime.UtcNow,
            PricingLevel = PricingLevel.Premium
        });
        var labels = Enumerable.Range(1, 15).Select(index => new FinancialLabel { Name = $"Label {index:00}" }).ToList();
        context.FinancialLabels.AddRange(labels);

        var random = new Random(20_261_223);
        var today = DateTime.UtcNow.Date;
        for (var index = 0; index < entryCount; index++)
        {
            var merchant = random.Next(_merchants);
            var entry = new CashEntry(0, today.AddDays(-index / _entriesPerDay), -random.Next(500, 40_000) / 100m)
            {
                UserId = BenchmarkOptions.UserId,
                CurrencyId = _currencyId,
                ContractorDetails = $"MERCHANT {merchant:00} BRANCH {random.Next(1, 200)}",
                Description = $"CARD PAYMENT {random.Next(100_000, 999_999)} MERCHANT {merchant:00}"
            };
            // Some of the history was labelled before the rules existed.
            if (random.Next(100) < 30) entry.Labels.Add(labels[random.Next(labels.Count)]);
            context.CurrencyEntries.Add(entry);
        }

        // One rule per merchant, the way a user tidies up a bank import: a clean name and a label.
        for (var merchant = 0; merchant < _merchants * matchingPercent / 100; merchant++)
        {
            context.TransactionRules.Add(new TransactionRuleDefinition
            {
                UserId = BenchmarkOptions.UserId,
                Name = $"Merchant {merchant:00}",
                Order = merchant + 1,
                ConditionsJson = $$"""[{"type":"Contractor","pattern":"merchant {{merchant:00}}"}]""",
                ActionsJson = $$"""[{"type":"NormalizeContractor","value":"Merchant {{merchant:00}}"},{"type":"SetLabels","labels":["{{labels[merchant % labels.Count].Name}}"]}]"""
            });
        }

        context.FinancialAlerts.AddRange(
            new FinancialAlert(BenchmarkOptions.UserId, "Monthly spending", AlertType.CategorySpending, AlertComparisonOperator.GreaterThan, 100m,
                currencyId: _currencyId, labelName: labels[0].Name),
            new FinancialAlert(BenchmarkOptions.UserId, "Large transaction", AlertType.LargeTransaction, AlertComparisonOperator.GreaterThan, 350m,
                AlertEvaluationPeriod.Last30Days, _currencyId));

        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        foreach (var table in _tables)
            await server.Execute($"""DROP TABLE IF EXISTS "bench_{table}"; CREATE TABLE "bench_{table}" AS TABLE "{table}" """);
    }

    /// <summary>Puts the pristine rows back and settles the server, so no run inherits dead rows or pending writes.</summary>
    public async Task Restore()
    {
        foreach (var table in _tables)
            await server.Execute($"""TRUNCATE "{table}" CASCADE; INSERT INTO "{table}" SELECT * FROM "bench_{table}"; ANALYZE "{table}" """);
        await server.Execute("CHECKPOINT");
    }

    /// <summary>A hash of everything a run writes, except the time an alert was evaluated.</summary>
    public Task<string> Fingerprint() => server.Scalar("""
        SELECT md5(concat(
            (SELECT string_agg(e::text, '|' ORDER BY e."EntryId") FROM "CurrencyEntries" e),
            (SELECT string_agg(l::text, '|' ORDER BY l."CurrencyAccountEntryEntryId", l."LabelsId") FROM "CurrencyAccountEntryFinancialLabel" l),
            (SELECT string_agg(concat_ws(',', a."Title", a."LastStatus", a."LastTriggeredValue", a."LastTriggeredConditionFingerprint"), '|' ORDER BY a."Title") FROM "FinancialAlerts" a)))
        """);
}