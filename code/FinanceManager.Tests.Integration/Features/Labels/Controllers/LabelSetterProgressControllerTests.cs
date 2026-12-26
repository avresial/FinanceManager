using FinanceManager.Api.Features.Labels.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Dtos;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Labels.Controllers;

[Trait("Category", "Integration")]
public class LabelSetterProgressControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        var trackerMock = new Mock<ILabelSetterProgressTracker>();
        trackerMock.Setup(x => x.GetSnapshot())
            .Returns(new LabelSetterProgressSnapshot(new LabelSetterJobProgress(20, 30, 12, DateTime.UtcNow), 2));
        services.AddSingleton(trackerMock.Object);
    }

    [Fact]
    public async Task Get_AsAdmin_ReturnsProgressSnapshot()
    {
        Authorize("admin", 1, UserRole.Admin);

        var response = await Client.GetAsync("api/LabelSetterProgress", TestContext.Current.CancellationToken);

        Assert.True(response.IsSuccessStatusCode);

        Authorize("user", 2, UserRole.User);
        var forbidden = await Client.GetAsync("api/LabelSetterProgress", TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}