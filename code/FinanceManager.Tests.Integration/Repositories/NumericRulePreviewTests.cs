using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.TransactionRules;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.TransactionRules.Commands;
using FinanceManager.Domain.TransactionRules.Conditions;
using FinanceManager.Domain.TransactionRules.Dtos;
using FinanceManager.Domain.TransactionRules.Models;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Labels.Repositories;
using FinanceManager.Infrastructure.Features.TransactionRules.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class NumericRulePreviewTests
{
    private static readonly DateTime _day = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("InMemory")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task NumericPreviewMatchesUnfilteredHistoryAcrossOwnersPagesAndDecimalBounds(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var options = await Options(provider, ct);
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync(ct);

        var attached = new FinancialLabel { Name = "Attached" };
        context.FinancialLabels.AddRange(attached, new FinancialLabel { Name = "Preview" });
        var owner = new UserDto { Login = "preview-owner", Password = "unused", CreationDate = _day };
        var other = new UserDto { Login = "preview-other", Password = "unused", CreationDate = _day };
        context.Users.AddRange(owner, other);
        await context.SaveChangesAsync(ct);

        // The text match is buried beyond the first candidate page, with its ties spanning that page's cursor.
        var oldMatches = Enumerable.Range(0, 6)
            .Select(_ => new CashEntry(0, _day, -99.99m) { UserId = owner.Id, ContractorDetails = "ACME-123", Labels = [attached] })
            .ToArray();
        context.CurrencyEntries.AddRange(oldMatches);
        await context.SaveChangesAsync(ct);
        var expectedIds = oldMatches.Select(entry => entry.EntryId).OrderDescending().Take(5).ToArray();
        context.CurrencyEntries.AddRange(Enumerable.Range(0, 200)
            .Select(_ => new CashEntry(0, _day, -99.99m) { UserId = owner.Id, ContractorDetails = "ACME-abc" }));
        context.CurrencyEntries.AddRange(
            Entry(owner.Id, 0m), Entry(owner.Id, 0.01m), Entry(owner.Id, -0.01m),
            Entry(owner.Id, 10m), Entry(owner.Id, -10m), Entry(owner.Id, 10.01m), Entry(owner.Id, -10.01m),
            Entry(owner.Id, 9_999_999_999_999_999.99m),
            Entry(other.Id, -99.99m, "ACME-123"), Entry(other.Id, 20m), Entry(other.Id, 0m));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var history = new CashTransactionRepository(context);
        var unfiltered = new Mock<ICashTransactionReader>(MockBehavior.Strict);
        unfiltered.Setup(reader => reader.GetHistory(It.IsAny<int>(), It.IsAny<OwnerHistoryQuery>(), It.IsAny<CancellationToken>()))
            .Returns((int userId, OwnerHistoryQuery query, CancellationToken token) =>
                history.GetHistory(userId, new(null, null, query.Take, query.Boundary), token));
        var service = Service(context, history);
        var reference = Service(context, unfiltered.Object);
        var before = await Ledger(context, ct);

        // With Take = 1, a foreign match or a newer amount outside the requested cent must never fill the page.
        var firstCandidate = await history.GetHistory(owner.Id, new CashRulePreviewQuery(1, null,
            [new AmountCondition(TransactionDirection.Expense, 99.99m, AmountComparison.Equal)]), ct);
        var first = Assert.Single(firstCandidate);
        Assert.Equal((-99.99m, "ACME-abc"), (first.ValueChange, first.ContractorDetails));

        var text = new TransactionRuleConditionDto
        {
            Type = "Contractor",
            Pattern = @"^acme-\d+$",
            MatchOperator = TextMatchOperator.RegularExpression
        };
        var range = new TransactionRuleConditionDto
        {
            Type = "Amount",
            Direction = TransactionDirection.Expense,
            MinAmount = 99.98m,
            MaxAmount = 99.99m
        };
        var mixed = await Agree(range, text);
        Assert.Equal(expectedIds, mixed.Select(result => result.TransactionId));
        Assert.All(mixed, result =>
        {
            Assert.Equal(["Attached"], result.Before.Labels);
            Assert.Equal(["Attached", "Preview"], result.After.Labels);
            Assert.True(result.HasChanges);
        });
        Assert.Equal(expectedIds, (await Agree(text)).Select(result => result.TransactionId));
        Assert.Empty(await Agree(range, Direction(TransactionDirection.Income)));
        Assert.Equal(0m, Assert.Single(await Agree(Direction(TransactionDirection.Transfer))).Amount);
        Assert.Single(await Agree(Amount(TransactionDirection.Transfer, 0m, AmountComparison.Equal)));
        Assert.Empty(await Agree(Amount(TransactionDirection.Transfer, 0m, AmountComparison.GreaterThan)));

        foreach (var direction in new[] { TransactionDirection.Income, TransactionDirection.Expense })
            foreach (var comparison in Enum.GetValues<AmountComparison>())
                foreach (var threshold in new[] { 10m, 10.001m, 9_999_999_999_999_999.99m, decimal.MaxValue })
                    await Agree(Amount(direction, threshold, comparison));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.TestAsync(owner.Id, Draft(range), cancelled.Token));
        Assert.Equal(expectedIds, (await service.TestAsync(owner.Id, Draft(range, text), ct)).Select(result => result.TransactionId));
        Assert.Equal(before, await Ledger(context, ct));
        Assert.Empty(await context.TransactionRules.ToListAsync(ct));

        async Task<IReadOnlyList<TransactionRuleTestResultDto>> Agree(params TransactionRuleConditionDto[] conditions)
        {
            var draft = Draft(conditions);
            var actual = await service.TestAsync(owner.Id, draft, ct);
            Assert.Equal(await reference.TestAsync(owner.Id, draft, ct), actual);
            return actual;
        }
    }

    private static CashEntry Entry(int userId, decimal change, string contractor = "unrelated") =>
        new(0, _day.AddDays(1), change) { UserId = userId, ContractorDetails = contractor };

    private static TransactionRuleConditionDto Direction(TransactionDirection direction) =>
        new() { Type = "Direction", Direction = direction };

    private static TransactionRuleConditionDto Amount(TransactionDirection direction, decimal threshold, AmountComparison comparison) =>
        new() { Type = "Amount", Direction = direction, Threshold = threshold, Comparison = comparison };

    private static CreateTransactionRule Draft(params TransactionRuleConditionDto[] conditions) =>
        new("Draft", conditions, [new() { Type = "SetLabels", Labels = ["Preview"] }]);

    private static TransactionRuleService Service(AppDbContext context, ICashTransactionReader reader) =>
        new(new TransactionRuleRepository(context), new TransactionRuleEngineService(), new FinancialLabelsRepository(context),
            reader, new CashEntryRepository(context), new Mock<IFinancialAlertService>(MockBehavior.Strict).Object,
            NullLogger<TransactionRuleService>.Instance);

    private static async Task<string[]> Ledger(AppDbContext context, CancellationToken ct)
    {
        var entries = await context.CurrencyEntries.AsNoTracking().Include(entry => entry.Labels)
            .OrderBy(entry => entry.EntryId).ToListAsync(ct);
        return [.. entries.Select(entry => $"{entry.EntryId}|{entry.UserId}|{entry.ValueChange}|{entry.Description}|{entry.ContractorDetails}|{string.Join(",", entry.Labels.Select(label => label.Id).Order())}")];
    }

    private static async Task<DbContextOptions<AppDbContext>> Options(string provider, CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        if (provider == "InMemory")
            return options.UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), "Docker is required for live database tests.");
        return provider == "PostgreSql"
            ? options.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct)).Options
            : options.UseSqlServer(await SharedDatabaseServers.NewSqlServerDatabase(ct)).Options;
    }
}