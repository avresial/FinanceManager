using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Infrastructure.Features.Labels.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class SqliteFinancialLabelsRepositoryTests
{
    [Fact]
    public async Task GetPage_PagesLabelsBeforeJoiningClassifications()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(cancellationToken);
        var commands = new List<string>();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .LogTo(commands.Add, [RelationalEventId.CommandExecuted])
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync(cancellationToken);
        context.FinancialLabels.AddRange(
            new FinancialLabel { Id = 50, Name = "First alphabetically" },
            new FinancialLabel
            {
                Id = 30,
                Name = "Middle by ID",
                Classifications =
                [
                    new() { Kind = "SpendingNecessity", Value = "Essential" },
                    new() { Kind = "OtherKind", Value = "OtherValue" }
                ]
            },
            new FinancialLabel { Id = 10, Name = "Last alphabetically" });
        await context.SaveChangesAsync(cancellationToken);
        commands.Clear();
        var repository = new FinancialLabelsRepository(context);

        var label = Assert.Single(await repository.GetPage(1, 1, cancellationToken));

        Assert.Equal(30, label.Id);
        Assert.Equal("Middle by ID", label.Name);
        Assert.Equal(
            [("OtherKind", "OtherValue"), ("SpendingNecessity", "Essential")],
            label.Classifications.OrderBy(x => x.Kind, StringComparer.Ordinal).Select(x => (x.Kind, x.Value)));
        var command = Assert.Single(commands);
        Assert.Contains("LIMIT", command, StringComparison.Ordinal);
        Assert.Contains("OFFSET", command, StringComparison.Ordinal);
        Assert.True(command.IndexOf("LIMIT", StringComparison.Ordinal) <
            command.IndexOf("LEFT JOIN", StringComparison.Ordinal), command);

        Assert.Equal([10, 30], (await repository.GetPage(-1, 2, cancellationToken)).Select(x => x.Id));
        Assert.Equal(50, Assert.Single(await repository.GetPage(2, 5, cancellationToken)).Id);
        Assert.Empty(await repository.GetPage(3, 5, cancellationToken));

        commands.Clear();
        Assert.Empty(await repository.GetPage(0, 0, cancellationToken));
        Assert.Empty(await repository.GetPage(1, -1, cancellationToken));
        Assert.Empty(commands);
    }

    [Fact]
    public async Task RequestedLabels_KeepClassificationsAndCatalogOrder_WithLargeIdSet()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(cancellationToken);
        var commands = new List<string>();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .LogTo(commands.Add, [RelationalEventId.CommandExecuted])
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync(cancellationToken);
        context.FinancialLabels.AddRange(
            new FinancialLabel
            {
                Id = 3000,
                Name = "Classified",
                Classifications =
                [
                    new() { Kind = "First", Value = "One" },
                    new() { Kind = "Second", Value = "Two" }
                ]
            },
            new FinancialLabel { Id = 2, Name = "Excluded" },
            new FinancialLabel { Id = 1, Name = "Included" });
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
        var repository = new FinancialLabelsRepository(context);
        int[] ids = [.. Enumerable.Range(3, 2998).Reverse(), 1];
        commands.Clear();

        var labels = await repository.GetLabelsByIds(ids, cancellationToken);
        Assert.Equal([1, 3000], labels.Select(x => x.Id));
        Assert.Equal(["First", "Second"], labels[1].Classifications.Select(x => x.Kind).Order(StringComparer.Ordinal));
        Assert.Empty(context.ChangeTracker.Entries());
        Assert.Contains("WHERE", Assert.Single(commands), StringComparison.Ordinal);
    }
}