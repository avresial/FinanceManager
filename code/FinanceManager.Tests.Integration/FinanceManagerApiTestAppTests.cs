using FinanceManager.Api.Features.Labels.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace FinanceManager.Tests.Integration;

public sealed class FinanceManagerApiTestAppTests
{
    [Fact]
    public void DefaultHost_DoesNotRunBackgroundLabelWorker()
    {
        using var app = new FinanceManagerApiTestApp();

        Assert.DoesNotContain(app.Services.GetServices<IHostedService>(),
            service => service is LabelSetterBackgroundService);
        Assert.NotNull(app.Services.GetRequiredService<ILabelSetterChannel>());
    }

    [Fact]
    public void Host_CanExplicitlyEnableBackgroundLabelWorker()
    {
        using var app = new FinanceManagerApiTestApp(services =>
            services.AddHostedService<LabelSetterBackgroundService>());

        Assert.Single(app.Services.GetServices<IHostedService>(),
            service => service is LabelSetterBackgroundService);
    }

    [Fact]
    public async Task UnknownRoute_AnswersWithTheClientPage()
    {
        using var app = new FinanceManagerApiTestApp();

        using var response = await app.Client.GetAsync("/no-such-page", TestContext.Current.CancellationToken);

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}