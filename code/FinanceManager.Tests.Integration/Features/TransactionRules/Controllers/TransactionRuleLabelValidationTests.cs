using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.TransactionRules.Commands;
using FinanceManager.Domain.TransactionRules.Dtos;
using FinanceManager.Domain.TransactionRules.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.TransactionRules.Controllers;

/// <summary>Saving rules through the real service: a label that does not exist refuses the whole save.</summary>
[Collection("api")]
[Trait("Category", "Integration")]
public sealed class TransactionRuleLabelValidationTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _userId = 735;
    private TestDatabase? _testDatabase;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _testDatabase = new TestDatabase();

        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor != null)
            services.Remove(descriptor);

        services.AddSingleton(_testDatabase.Context);
    }

    [Theory]
    [InlineData(new[] { "Bills", " rent " }, null)]
    [InlineData(new[] { "Holidays" }, "Label 'Holidays' does not exist.")]
    [InlineData(new[] { "Bills", "Holidays", "Pets", "holidays" }, "Labels 'Holidays', 'Pets' do not exist.")]
    public async Task Create_SavesOnlyWhenEveryLabelExists(string[] labels, string? reason)
    {
        await SeedLabels();

        using var response = await Client.PostAsJsonAsync("api/TransactionRules",
            new CreateTransactionRule("Rule", [], SetLabels(labels)), TestContext.Current.CancellationToken);

        if (reason is null)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Single(await Rules());
            return;
        }

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(reason, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await Rules());
    }

    [Theory]
    [InlineData(new[] { "rent" }, null)]
    [InlineData(new[] { "Holidays" }, "Label 'Holidays' does not exist.")]
    [InlineData(new[] { "Rent", "Holidays" }, "Label 'Holidays' does not exist.")]
    public async Task Update_SavesOnlyWhenEveryLabelExists(string[] labels, string? reason)
    {
        await SeedLabels();
        var rule = await SeedRule("Bills");
        // The app shares this context, so a save would change the seeded object too.
        var (name, actionsJson) = (rule.Name, rule.ActionsJson);

        using var response = await Client.PutAsJsonAsync($"api/TransactionRules/{rule.Id}",
            new UpdateTransactionRule("Renamed", [], SetLabels(labels)), TestContext.Current.CancellationToken);

        var saved = Assert.Single(await Rules());
        if (reason is null)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Renamed", saved.Name);
            return;
        }

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(reason, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(name, saved.Name);
        Assert.Equal(actionsJson, saved.ActionsJson);
    }

    [Fact]
    public async Task RuleWithAStoredUnknownLabel_CanBeOpenedSwitchedReorderedCorrectedAndDeleted()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedLabels();
        var rule = await SeedRule("Gone");
        var other = await SeedRule("Gone", order: 2);

        using var opened = await Client.GetAsync($"api/TransactionRules/{rule.Id}", ct);
        using var switched = await Client.PatchAsJsonAsync($"api/TransactionRules/{rule.Id}/enabled", false, ct);
        using var reordered = await Client.PostAsJsonAsync("api/TransactionRules/reorder",
            new ReorderTransactionRules([other.Id, rule.Id]), ct);
        using var corrected = await Client.PutAsJsonAsync($"api/TransactionRules/{rule.Id}",
            new UpdateTransactionRule(rule.Name, [], SetLabels("Bills")), ct);
        using var deleted = await Client.DeleteAsync($"api/TransactionRules/{other.Id}", ct);

        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, switched.StatusCode);
        Assert.Equal(HttpStatusCode.OK, reordered.StatusCode);
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(rule.Id, Assert.Single(await Rules()).Id);
    }

    private static TransactionRuleActionDto[] SetLabels(params string[] labels) =>
        [new() { Type = "SetLabels", Labels = [.. labels] }];

    private async Task SeedLabels()
    {
        Authorize("user", _userId, UserRole.User);
        _testDatabase!.Context.FinancialLabels.AddRange(new FinancialLabel { Name = "Bills" }, new FinancialLabel { Name = "Rent" });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<TransactionRuleDefinition> SeedRule(string label, int order = 1)
    {
        var rule = new TransactionRuleDefinition
        {
            UserId = _userId,
            Name = "Stored",
            Order = order,
            ConditionsJson = "[]",
            ActionsJson = $$"""[{"type":"SetLabels","labels":["{{label}}"]}]"""
        };
        _testDatabase!.Context.TransactionRules.Add(rule);
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return rule;
    }

    private Task<List<TransactionRuleDefinition>> Rules() =>
        _testDatabase!.Context.TransactionRules.AsNoTracking().Where(rule => rule.UserId == _userId)
            .ToListAsync(TestContext.Current.CancellationToken);
}