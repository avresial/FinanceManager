using FinanceManager.Benchmarks.Configuration;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.TransactionRules.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>
/// One owner with labels, rules, an instrument catalog and some saved rows, and the generated CSV rows to import. Everything is
/// synthetic and seeded with a fixed random seed. The saved rows overlap a few days of each file, so conflicts are covered too.
/// </summary>
internal sealed class ImportDataset(PostgresContainer server, DateTime utcNow)
{
    public const int CurrencyId = 0;

    private const int _merchants = 40;
    private const double _cashRowsPerDay = 2.7;
    private const int _instruments = 12;

    // Every this many days of a file is already saved in part.
    private const int _overlapEveryDays = 25;

    private static readonly string[] _tables = ["CurrencyEntries", "CurrencyAccountEntryFinancialLabel", "InvestmentTransactions"];

    public async Task Create(AppDbContext context)
    {
        context.Users.Add(new UserDto
        {
            Id = BenchmarkOptions.UserId,
            Login = BenchmarkOptions.UserName,
            Password = "unused",
            CreationDate = utcNow,
            PricingLevel = PricingLevel.Premium
        });
        var labels = Enumerable.Range(1, 15).Select(index => new FinancialLabel { Name = $"Label {index:00}" }).ToList();
        context.FinancialLabels.AddRange(labels);
        // Half of the merchants have a rule that cleans the name and sets a label.
        for (var merchant = 0; merchant < _merchants / 2; merchant++)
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

        for (var instrument = 0; instrument < _instruments; instrument++)
        {
            context.AssetListings.Add(new AssetListing
            {
                Asset = new Asset { Name = $"Synthetic Fund {instrument:00}", Type = AssetType.ETF, CreatedAt = utcNow, UpdatedAt = utcNow },
                Ticker = Ticker(instrument),
                ExchangeMic = "XTST",
                ExchangeName = "Test Exchange",
                TradingCurrency = "USD",
                CreatedAt = utcNow,
                UpdatedAt = utcNow
            });
        }

        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
    }

    /// <summary>Generates a cash file and saves a few of its rows, so those days conflict.</summary>
    public async Task<List<CurrencyEntryImport>> CreateCashFile(AppDbContext context, int rows)
    {
        var random = new Random(20_261_223);
        var file = Enumerable.Range(0, rows).Select(index =>
        {
            var merchant = random.Next(_merchants);
            return new CurrencyEntryImport(utcNow.Date.AddDays(-index / _cashRowsPerDay), -random.Next(500, 40_000) / 100m,
                $"MERCHANT {merchant:00} BRANCH {random.Next(1, 200)}", $"CARD PAYMENT {random.Next(100_000, 999_999)} MERCHANT {merchant:00}");
        }).ToList();

        await server.Execute("""TRUNCATE "CurrencyEntries", "InvestmentTransactions" RESTART IDENTITY CASCADE""");
        context.CurrencyEntries.AddRange(file.GroupBy(row => row.PostingDate.Date).Where((_, day) => day % _overlapEveryDays == 3).Select(day => day.First())
            .Select(row => new CashEntry(0, row.PostingDate, row.ValueChange)
            {
                UserId = BenchmarkOptions.UserId,
                CurrencyId = CurrencyId,
                Description = row.Description ?? string.Empty,
                ContractorDetails = row.ContractorDetails
            }));
        await Save(context);
        return file;
    }

    /// <summary>Generates a trades file over a few instruments and saves some of its trades, so those days conflict.</summary>
    public async Task<List<InvestmentTradeImportRow>> CreateTradesFile(AppDbContext context, int rows)
    {
        var random = new Random(20_261_223);
        var file = Enumerable.Range(0, rows).Select(index => new InvestmentTradeImportRow(index + 2,
            DateOnly.FromDateTime(utcNow).AddDays(-index), Ticker(random.Next(_instruments)),
            random.Next(5) == 0 ? InvestmentTransactionTypeDto.Sell : InvestmentTransactionTypeDto.Buy,
            random.Next(1, 500) / 10m, random.Next(1_000, 60_000) / 100m, "USD", null, random.Next(0, 500) / 100m, $"Trade {index}")).ToList();

        await server.Execute("""TRUNCATE "CurrencyEntries", "InvestmentTransactions" RESTART IDENTITY CASCADE""");
        var listings = context.AssetListings.ToDictionary(listing => listing.Ticker, listing => listing.Id);
        context.ChangeTracker.Clear();
        context.InvestmentTransactions.AddRange(file.Where((_, index) => index % _overlapEveryDays == 3).Select(row => new InvestmentTransaction
        {
            UserId = BenchmarkOptions.UserId,
            AssetListingId = listings[row.Instrument],
            Type = (InvestmentTransactionType)row.Type,
            Quantity = row.Quantity,
            UnitPrice = row.UnitPrice,
            Currency = row.Currency,
            TradeDate = row.TradeDate,
            Fee = row.Fee,
            CreatedAt = utcNow,
            UpdatedAt = utcNow
        }));
        await Save(context);
        return file;
    }

    /// <summary>Puts the saved rows back, restarts the generated ids and settles the server, so every run starts the same.</summary>
    public async Task Restore()
    {
        foreach (var table in _tables)
            await server.Execute($"""TRUNCATE "{table}" CASCADE; INSERT INTO "{table}" SELECT * FROM "bench_{table}"; ANALYZE "{table}" """);
        await server.Execute("""
            SELECT setval(pg_get_serial_sequence('"CurrencyEntries"', 'EntryId'), 1000000);
            SELECT setval(pg_get_serial_sequence('"InvestmentTransactions"', 'Id'), 1000000);
            CHECKPOINT
            """);
    }

    /// <summary>A hash of every saved row with its id and labels, except the time a trade was saved.</summary>
    public Task<string> Fingerprint() => server.Scalar("""
        SELECT md5(concat(
            (SELECT string_agg(e::text, '|' ORDER BY e."EntryId") FROM "CurrencyEntries" e),
            (SELECT string_agg(l::text, '|' ORDER BY l."CurrencyAccountEntryEntryId", l."LabelsId") FROM "CurrencyAccountEntryFinancialLabel" l),
            (SELECT string_agg((to_jsonb(t) - 'CreatedAt' - 'UpdatedAt')::text, '|' ORDER BY t."Id") FROM "InvestmentTransactions" t)))
        """);

    private async Task Save(AppDbContext context)
    {
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        foreach (var table in _tables)
            await server.Execute($"""DROP TABLE IF EXISTS "bench_{table}"; CREATE TABLE "bench_{table}" AS TABLE "{table}" """);
    }

    private static string Ticker(int instrument) => $"SYN{instrument:00}";
}