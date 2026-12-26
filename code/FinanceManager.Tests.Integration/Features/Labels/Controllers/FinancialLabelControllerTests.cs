using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Labels.Controllers;

[Trait("Category", "Integration")]
public class FinancialLabelControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider), IDisposable
{
    private TestDatabase? _testDatabase;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _testDatabase = new TestDatabase();

        // remove any registration for AppDbContext
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor != null)
            services.Remove(descriptor);

        services.AddSingleton(_testDatabase!.Context);
    }

    private async Task SeedWithTestFinancialLabel(string name = "Test Label")
    {
        if (await _testDatabase!.Context.FinancialLabels.AnyAsync(x => x.Name == name, TestContext.Current.CancellationToken))
            return;

        _testDatabase!.Context.FinancialLabels.Add(new FinancialLabel { Name = name });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("GET", "get-by-id", false)]
    [InlineData("GET", "get-by-index-and-count", false)]
    [InlineData("GET", "get-count", false)]
    [InlineData("POST", "add", true)]
    [InlineData("POST", "update-name", true)]
    [InlineData("POST", "add-classification", true)]
    [InlineData("DELETE", "delete", true)]
    [InlineData("GET", "suggestions", true)]
    public async Task Endpoint_EnforcesLabelAccess(string method, string route, bool requiresAdmin)
    {
        if (!requiresAdmin)
        {
            await SeedWithTestFinancialLabel();
            var labelId = await _testDatabase!.Context.FinancialLabels.Select(label => label.Id)
                .SingleAsync(TestContext.Current.CancellationToken);
            route += $"?id={labelId}&index=0&count=10";
        }

        using var anonymousRequest = new HttpRequestMessage(new HttpMethod(method), $"api/FinancialLabel/{route}");
        using var anonymousResponse = await Client.SendAsync(anonymousRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);

        Authorize("TestUser", 1, UserRole.User);
        using var userRequest = new HttpRequestMessage(new HttpMethod(method), $"api/FinancialLabel/{route}");
        using var userResponse = await Client.SendAsync(userRequest, TestContext.Current.CancellationToken);
        Assert.Equal(requiresAdmin ? HttpStatusCode.Forbidden : HttpStatusCode.OK, userResponse.StatusCode);

        if (requiresAdmin) return; // Admin writes are covered by the dedicated tests below.

        Authorize("Admin", 1, UserRole.Admin);
        using var adminRequest = new HttpRequestMessage(new HttpMethod(method), $"api/FinancialLabel/{route}");
        using var adminResponse = await Client.SendAsync(adminRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
    }

    [Fact]
    public async Task GetSuggestions_AsAdmin_ReturnsOk()
    {
        Authorize("Admin", 1, UserRole.Admin);

        using var response = await Client.GetAsync(
            "api/FinancialLabel/suggestions?maxSuggestions=0", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetCount_ReturnsCount()
    {
        await SeedWithTestFinancialLabel();
        Authorize("TestUser", 1, UserRole.User);

        var result = await new FinancialLabelHttpClient(Client).GetCount(TestContext.Current.CancellationToken);

        Assert.True(result > 0);
    }

    [Fact]
    public async Task Get_ReturnsLabel()
    {
        await SeedWithTestFinancialLabel();
        Authorize("TestUser", 1, UserRole.User);

        var labels = await new FinancialLabelHttpClient(Client).Get(0, 10, TestContext.Current.CancellationToken);
        var label = labels.FirstOrDefault();

        Assert.NotNull(label);
        var result = await new FinancialLabelHttpClient(Client).Get(label.Id, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(label.Id, result.Id);
    }

    [Fact]
    public async Task GetByIndexAndCount_ReturnsList()
    {
        await SeedWithTestFinancialLabel();
        Authorize("TestUser", 1, UserRole.User);

        var result = await new FinancialLabelHttpClient(Client).Get(0, 10, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.NotEmpty(result);
    }

    [Fact]
    public async Task Add_AddsLabel()
    {
        Authorize("Admin", 1, UserRole.Admin);

        var addResult = await new FinancialLabelHttpClient(Client).Add(new AddFinancialLabel("New Label"), TestContext.Current.CancellationToken);
        var existing = await new FinancialLabelHttpClient(Client).Get(0, 10, TestContext.Current.CancellationToken);

        Assert.True(addResult);
        Assert.Contains(existing, l => l.Name == "New Label");
    }

    [Fact]
    public async Task UpdateName_UpdatesLabel()
    {
        Authorize("Admin", 1, UserRole.Admin);

        await new FinancialLabelHttpClient(Client).Add(new AddFinancialLabel("New Label"), TestContext.Current.CancellationToken);

        var labels = await new FinancialLabelHttpClient(Client).Get(0, 10, TestContext.Current.CancellationToken);
        var label = labels.FirstOrDefault();

        Assert.NotNull(label);
        var updateResult = await new FinancialLabelHttpClient(Client).UpdateName(label.Id, "Updated Label", TestContext.Current.CancellationToken);

        Assert.True(updateResult);

        var updatedlabels = await new FinancialLabelHttpClient(Client).Get(0, 10, TestContext.Current.CancellationToken);
        Assert.Equal("Updated Label", updatedlabels.First().Name);
    }

    [Fact]
    public async Task AddClassification_StoresNormalizedClassification()
    {
        Authorize("Admin", 1, UserRole.Admin);

        await new FinancialLabelHttpClient(Client).Add(new AddFinancialLabel("Rent"), TestContext.Current.CancellationToken);
        var label = (await new FinancialLabelHttpClient(Client).Get(0, 10, TestContext.Current.CancellationToken)).Single();

        var updateResult = await new FinancialLabelHttpClient(Client).AddClassification(
            new AddFinancialLabelClassification(label.Id, "spendingnecessity", "essential"),
            TestContext.Current.CancellationToken);

        Assert.True(updateResult);

        var refreshedLabel = await new FinancialLabelHttpClient(Client).Get(label.Id, TestContext.Current.CancellationToken);

        Assert.NotNull(refreshedLabel);
        var classification = Assert.Single(refreshedLabel.Classifications);
        Assert.Equal(FinancialLabelClassificationCatalog.SpendingNecessityKind, classification.Kind);
        Assert.Equal(FinancialLabelClassificationCatalog.EssentialValue, classification.Value);
    }

    [Fact]
    public async Task Delete_DeletesLabel()
    {
        Authorize("Admin", 1, UserRole.Admin);

        await new FinancialLabelHttpClient(Client).Add(new AddFinancialLabel("New Label"), TestContext.Current.CancellationToken);
        var labels = await new FinancialLabelHttpClient(Client).Get(0, 10, TestContext.Current.CancellationToken);
        var label = labels.FirstOrDefault();

        Assert.NotNull(label);
        var deleteResult = await new FinancialLabelHttpClient(Client).Delete(label.Id, TestContext.Current.CancellationToken);

        Assert.True(deleteResult);

        var finalLabels = await new FinancialLabelHttpClient(Client).Get(0, 10, TestContext.Current.CancellationToken);
        Assert.Empty(finalLabels);
    }

    [Theory]
    [InlineData("Salary")]
    [InlineData("salary")]
    public async Task Delete_SalaryLabel_IsRefusedWithReason(string storedName)
    {
        var id = await AddLabel(storedName);
        Authorize("Admin", 1, UserRole.Admin);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new FinancialLabelHttpClient(Client).Delete(id, TestContext.Current.CancellationToken));

        Assert.Equal("The \"Salary\" label cannot be deleted. It is used to find salary payments for the What you keep and Investment rate cards.", error.Message);
        Assert.Equal([storedName], await LabelNames());
    }

    [Fact]
    public async Task UpdateName_SalaryLabelToAnotherName_IsRefusedWithReason()
    {
        var id = await AddLabel("Salary");
        Authorize("Admin", 1, UserRole.Admin);

        using var response = await Client.PostAsync(
            $"api/FinancialLabel/update-name?id={id}&name=Income", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("cannot be renamed", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["Salary"], await LabelNames());
    }

    [Theory]
    [InlineData("Salary", "Salary", "Salary")]
    [InlineData("Salary", " SALARY ", "SALARY")]
    [InlineData("Groceries", "groceries", "groceries")]
    [InlineData("Groceries ", "Groceries", "Groceries")]
    public async Task UpdateName_KeepingItsOwnName_IsAllowed(string storedName, string newName, string expected)
    {
        var id = await AddLabel(storedName);
        Authorize("Admin", 1, UserRole.Admin);

        Assert.True(await new FinancialLabelHttpClient(Client).UpdateName(id, newName, TestContext.Current.CancellationToken));
        Assert.Equal([expected], await LabelNames());
    }

    [Fact]
    public async Task UpdateName_OfALabelThatIsGone_IsNotReportedAsSaved()
    {
        var id = await AddLabel("Groceries");
        Authorize("Admin", 1, UserRole.Admin);
        var client = new FinancialLabelHttpClient(Client);
        Assert.True(await client.Delete(id, TestContext.Current.CancellationToken));

        Assert.False(await client.UpdateName(id, "Food", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Salary", "salary")]
    [InlineData("Groceries", "Groceries")]
    [InlineData("Groceries", " gROCERIES ")]
    [InlineData("Groceries ", "groceries")]
    public async Task NameOfAnotherLabel_IsRefusedByRenameAndAdd(string storedName, string newName)
    {
        await AddLabel(storedName);
        var otherId = await AddLabel("Bonus");
        Authorize("Admin", 1, UserRole.Admin);
        var client = new FinancialLabelHttpClient(Client);

        var rename = await Assert.ThrowsAsync<InvalidOperationException>(() => client.UpdateName(otherId, newName, TestContext.Current.CancellationToken));
        var add = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Add(new AddFinancialLabel(newName), TestContext.Current.CancellationToken));

        Assert.Equal($"A label named \"{storedName}\" already exists.", rename.Message);
        Assert.Equal(rename.Message, add.Message);
        Assert.Equal(["Bonus", storedName], await LabelNames());
    }

    [Fact]
    public async Task Add_StoresTheNameWithoutSurroundingSpaces()
    {
        Authorize("Admin", 1, UserRole.Admin);

        Assert.True(await new FinancialLabelHttpClient(Client).Add(new AddFinancialLabel("  Pet care "), TestContext.Current.CancellationToken));
        Assert.Equal(["Pet care"], await LabelNames());
    }

    [Fact]
    public async Task ExistingDuplicates_CanBeRenamedAndRemoved()
    {
        await AddLabel("Groceries");
        var secondId = await AddLabel("Groceries");
        var thirdId = await AddLabel("groceries");
        Authorize("Admin", 1, UserRole.Admin);
        var client = new FinancialLabelHttpClient(Client);

        Assert.True(await client.UpdateName(secondId, "Pet care", TestContext.Current.CancellationToken));
        Assert.True(await client.Delete(thirdId, TestContext.Current.CancellationToken));

        Assert.Equal(["Groceries", "Pet care"], await LabelNames());
    }

    [Fact]
    public async Task UpdateName_ExpectingAnotherName_ChangesNothing()
    {
        var id = await AddLabel("Stories");
        Authorize("Admin", 1, UserRole.Admin);
        var client = new FinancialLabelHttpClient(Client);

        await Assert.ThrowsAsync<LabelChangedException>(() => client.UpdateName(id, "Books", "Novels", TestContext.Current.CancellationToken));
        Assert.Equal(["Stories"], await LabelNames());

        Assert.True(await client.UpdateName(id, "Books", "Stories", TestContext.Current.CancellationToken));
        Assert.Equal(["Books"], await LabelNames());
    }

    [Fact]
    public async Task AddClassification_ExpectingAnotherValue_ChangesNothing()
    {
        var id = await AddLabel("Rent");
        Authorize("Admin", 1, UserRole.Admin);
        var client = new FinancialLabelHttpClient(Client);
        Task<bool> Set(string value, string? expected) => client.AddClassification(
            new(id, FinancialLabelClassificationCatalog.SpendingNecessityKind, value, expected), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<LabelChangedException>(() => Set("Want", "Essential"));
        Assert.True(await Set("Investment", null));
        await Assert.ThrowsAsync<LabelChangedException>(() => Set("Want", "Essential"));
        Assert.True(await Set("Essential", "Investment"));

        var stored = await _testDatabase!.Context.FinancialLabelClassifications.AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Essential", stored.Value);
    }

    [Fact]
    public async Task UpdateName_RenamesTheLabelInTransactionRules()
    {
        var id = await AddLabel("Food");
        _testDatabase!.Context.TransactionRules.Add(new()
        {
            UserId = 2,
            Name = "Shops",
            Order = 1,
            ActionsJson = """[{"type":"setLabels","labels":["food"]}]"""
        });
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Authorize("Admin", 1, UserRole.Admin);

        Assert.True(await new FinancialLabelHttpClient(Client).UpdateName(id, "Groceries", TestContext.Current.CancellationToken));

        var rule = await _testDatabase.Context.TransactionRules.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("""[{"type":"setLabels","labels":["Groceries"]}]""", rule.ActionsJson);
    }

    [Fact]
    public async Task UpdateName_ToSalaryWhenTheLabelIsMissing_RestoresIt()
    {
        var id = await AddLabel("Income");
        Authorize("Admin", 1, UserRole.Admin);

        Assert.True(await new FinancialLabelHttpClient(Client).UpdateName(id, "Salary", TestContext.Current.CancellationToken));
        Assert.Equal(["Salary"], await LabelNames());
    }

    [Fact]
    public async Task Delete_DuplicateSalaryLabel_KeepsTheLastOne()
    {
        var firstId = await AddLabel("Salary");
        var secondId = await AddLabel("salary");
        Authorize("Admin", 1, UserRole.Admin);
        var client = new FinancialLabelHttpClient(Client);

        Assert.True(await client.Delete(secondId, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Delete(firstId, TestContext.Current.CancellationToken));

        Assert.Equal(["Salary"], await LabelNames());
    }

    private async Task<int> AddLabel(string name)
    {
        var label = new FinancialLabel { Name = name };
        _testDatabase!.Context.FinancialLabels.Add(label);
        await _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return label.Id;
    }

    private async Task<List<string>> LabelNames() =>
        [.. (await _testDatabase!.Context.FinancialLabels.AsNoTracking().Select(label => label.Name).ToListAsync(TestContext.Current.CancellationToken)).Order(StringComparer.Ordinal)];

    public override void Dispose()
    {
        base.Dispose();
        if (_testDatabase is null)
            return;

        _testDatabase.Dispose();
        _testDatabase = null;
        GC.SuppressFinalize(this);
    }
}