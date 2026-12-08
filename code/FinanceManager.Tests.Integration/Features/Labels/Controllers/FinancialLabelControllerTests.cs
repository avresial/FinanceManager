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