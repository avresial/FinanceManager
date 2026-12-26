using FinanceManager.Application.Labels.Changes;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.TransactionRules.Entities;
using FinanceManager.Domain.TransactionRules.Repositories;
using FinanceManager.Infrastructure.Features.Labels.Repositories;
using FinanceManager.Infrastructure.Features.TransactionRules.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Infrastructure.Shared.Persistence;
using FinanceManager.Tests.Integration.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Labels.Changes;

/// <summary>Renaming a label and the transaction rules that name it, on relational databases, where the transaction is real.</summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class LabelRenameTests
{
    [Theory]
    [InlineData("Sqlite", "Food", "Groceries")]
    [InlineData("Sqlite", "Food", "FOOD")]
    [InlineData("Sqlite", "Żywność", "Zakupy")]
    [InlineData("PostgreSql", "Food", "Groceries")]
    [InlineData("PostgreSql", "Żywność", "Zakupy")]
    [InlineData("SqlServer", "Food", "Groceries")]
    public async Task Rename_UpdatesTheRulesOfAllUsersThatNameTheLabel(string provider, string oldName, string newName)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await Database.Create(provider, ct);
        var labelId = await database.AddLabel(oldName, ct);
        await database.AddLabel("Rent", ct);
        var conditions = $$"""[{"type":"description","pattern":"{{oldName}}"}]""";
        var first = await database.AddRule(1, Labels(oldName.ToLowerInvariant(), "Rent"), ct, conditions);
        var second = await database.AddRule(2, Labels(oldName), ct);
        var unrelated = await database.AddRule(2, Labels("Rent"), ct, conditions);
        var unreadable = await database.AddRule(2, $"not json \"labels\":[\"{oldName}\"", ct);

        await using var context = database.NewContext();
        Assert.Equal(LabelChangeOutcome.Saved, (await Service(context).Rename(labelId, newName, cancellationToken: ct)).Outcome);

        Assert.Equal(newName, await database.LabelName(labelId, ct));
        // The stored order stays: the renamed label was first.
        Assert.Equal([newName, "Rent"], await database.LabelsOf(first, ct));
        Assert.Equal([newName], await database.LabelsOf(second, ct));
        Assert.Equal(conditions, (await database.Rule(first, ct)).ConditionsJson);
        Assert.NotNull((await database.Rule(first, ct)).UpdatedAt);
        Assert.Null((await database.Rule(unrelated, ct)).UpdatedAt);
        Assert.Equal(unreadable.ActionsJson, (await database.Rule(unreadable, ct)).ActionsJson);
    }

    [Fact]
    public async Task Rename_DuplicateLabelThatRulesDoNotUse_LeavesTheRules()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await Database.Create("Sqlite", ct);
        await database.AddLabel("Food", ct);
        var duplicateId = await database.AddLabel("food", ct);
        var rule = await database.AddRule(1, Labels("Food"), ct);

        await using var context = database.NewContext();
        Assert.Equal(LabelChangeOutcome.Saved, (await Service(context).Rename(duplicateId, "Snacks", cancellationToken: ct)).Outcome);

        Assert.Equal(["Food"], await database.LabelsOf(rule, ct));
    }

    [Fact]
    public async Task Rename_WhenTheRulesCannotBeSaved_KeepsTheOldName()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await Database.Create("Sqlite", ct);
        var labelId = await database.AddLabel("Food", ct);
        var rule = await database.AddRule(1, Labels("Food"), ct);
        await database.NewContext().Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_rules BEFORE UPDATE ON TransactionRules BEGIN SELECT RAISE(ABORT, 'no'); END", ct);

        await using var context = database.NewContext();
        await Assert.ThrowsAsync<DbUpdateException>(() => Service(context).Rename(labelId, "Groceries", cancellationToken: ct));

        Assert.Equal("Food", await database.LabelName(labelId, ct));
        Assert.Equal(["Food"], await database.LabelsOf(rule, ct));
    }

    [Fact]
    public async Task Rename_WhenARuleIsEditedMeanwhile_FailsInsteadOfOverwritingTheEdit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await Database.Create("PostgreSql", ct);
        var labelId = await database.AddLabel("Food", ct);
        var rule = await database.AddRule(1, Labels("Food"), ct);
        await using var context = database.NewContext();
        var repository = new TransactionRuleRepository(context);
        var editedMeanwhile = new Mock<ITransactionRuleRepository>();
        editedMeanwhile.Setup(x => x.GetUsingLabel("Food", It.IsAny<CancellationToken>()))
            .Returns(async (string name, CancellationToken token) =>
            {
                var rules = await repository.GetUsingLabel(name, token);
                await using var other = database.NewContext();
                var edited = await other.TransactionRules.SingleAsync(x => x.Id == rule.Id, token);
                edited.ActionsJson = Labels("Food", "Rent");
                await other.SaveChangesAsync(token);
                return rules;
            });
        editedMeanwhile.Setup(x => x.SaveChanges(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) => repository.SaveChanges(token));

        await Assert.ThrowsAnyAsync<Exception>(() => Service(context, editedMeanwhile.Object).Rename(labelId, "Groceries", cancellationToken: ct));

        Assert.Equal("Food", await database.LabelName(labelId, ct));
        Assert.Equal(["Food", "Rent"], await database.LabelsOf(rule, ct));
    }

    [Fact]
    public async Task SwitchingARuleOff_AfterARename_KeepsTheNewName()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await Database.Create("Sqlite", ct);
        var labelId = await database.AddLabel("Food", ct);
        var rule = await database.AddRule(1, Labels("Food"), ct);
        await using var switching = database.NewContext();
        var repository = new TransactionRuleRepository(switching);
        var loaded = (await repository.GetById(1, rule.Id, ct))!;

        await using var renaming = database.NewContext();
        Assert.Equal(LabelChangeOutcome.Saved, (await Service(renaming).Rename(labelId, "Groceries", cancellationToken: ct)).Outcome);
        loaded.IsEnabled = false;
        await repository.Update(loaded, ct);

        Assert.Equal(["Groceries"], await database.LabelsOf(rule, ct));
        Assert.False((await database.Rule(rule, ct)).IsEnabled);
    }

    private static LabelChangeService Service(AppDbContext context, ITransactionRuleRepository? rules = null) =>
        new(new FinancialLabelsRepository(context), rules ?? new TransactionRuleRepository(context), new EfAtomicOperation(context));

    private static string Labels(params string[] names) =>
        System.Text.Json.JsonSerializer.Serialize(new[] { new { type = "setLabels", labels = names } });

    internal sealed class Database(DbContextOptions<AppDbContext> options, Func<ValueTask> remove) : IAsyncDisposable
    {
        private int _order;

        public static async Task<Database> Create(string provider, CancellationToken cancellationToken)
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            Func<ValueTask>? remove = null;
            try
            {
                if (provider == "Sqlite")
                {
                    var connection = new SqliteConnection("DataSource=:memory:");
                    remove = connection.DisposeAsync;
                    await connection.OpenAsync(cancellationToken);
                    builder.UseSqlite(connection);
                }
                else
                {
                    Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(cancellationToken), $"Docker is required for the {provider} rename test.");
                    var containerName = $"fm-label-rename-{Guid.NewGuid():N}";
                    remove = async () => await DisposableDatabaseServer.Remove(containerName);
                    if (provider == "PostgreSql")
                        builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, cancellationToken));
                    else
                        builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, cancellationToken));
                }

                var database = new Database(builder.Options, remove);
                await using var context = database.NewContext();
                await context.Database.EnsureCreatedAsync(cancellationToken);
                UserDto[] users = [new() { Login = "first", Password = "unused", CreationDate = DateTime.UtcNow },
                    new() { Login = "second", Password = "unused", CreationDate = DateTime.UtcNow }];
                foreach (var user in users)
                {
                    context.Users.Add(user);
                    await context.SaveChangesAsync(cancellationToken);
                    database.UserIds.Add(user.Id);
                }

                return database;
            }
            catch
            {
                if (remove is not null)
                {
                    try
                    {
                        await remove();
                    }
                    catch
                    {
                        // Preserve the setup failure if cleanup also fails.
                    }
                }

                throw;
            }
        }

        public List<int> UserIds { get; } = [];

        public AppDbContext NewContext() => new(options);

        public async Task<int> AddLabel(string name, CancellationToken cancellationToken)
        {
            await using var context = NewContext();
            var label = new FinancialLabel { Name = name };
            context.FinancialLabels.Add(label);
            await context.SaveChangesAsync(cancellationToken);
            return label.Id;
        }

        public async Task<TransactionRuleDefinition> AddRule(int user, string actionsJson, CancellationToken cancellationToken, string conditionsJson = "[]")
        {
            await using var context = NewContext();
            var rule = new TransactionRuleDefinition
            {
                UserId = UserIds[user - 1],
                Name = "Rule",
                Order = ++_order,
                ConditionsJson = conditionsJson,
                ActionsJson = actionsJson
            };
            context.TransactionRules.Add(rule);
            await context.SaveChangesAsync(cancellationToken);
            return rule;
        }

        public async Task<TransactionRuleDefinition> Rule(TransactionRuleDefinition rule, CancellationToken cancellationToken)
        {
            await using var context = NewContext();
            return await context.TransactionRules.AsNoTracking().SingleAsync(x => x.Id == rule.Id, cancellationToken);
        }

        public async Task<string[]> LabelsOf(TransactionRuleDefinition rule, CancellationToken cancellationToken)
        {
            using var json = System.Text.Json.JsonDocument.Parse((await Rule(rule, cancellationToken)).ActionsJson);
            return [.. json.RootElement[0].GetProperty("labels").EnumerateArray().Select(label => label.GetString()!)];
        }

        public async Task<string> LabelName(int id, CancellationToken cancellationToken)
        {
            await using var context = NewContext();
            return (await context.FinancialLabels.AsNoTracking().SingleAsync(x => x.Id == id, cancellationToken)).Name;
        }

        public ValueTask DisposeAsync() => remove();
    }
}