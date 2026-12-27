using FinanceManager.Api;
using FinanceManager.Api.Features.Identity.Guest;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

[Trait("Category", "Unit")]
public class GuestSessionOptionsTests
{
    private static async Task<GuestSessionOptions> Bind(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(x => $"{GuestSessionOptions.SectionName}:{x.Key}", x => (string?)x.Value))
            .Build();
        var services = new ServiceCollection();
        services.AddApiBackgroundServices(configuration);
        using var provider = services.BuildServiceProvider();
        // What the host runs before it starts, so a wrong value stops the server instead of the first visitor.
        await provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken);
        return provider.GetRequiredService<IOptions<GuestSessionOptions>>().Value;
    }

    [Fact]
    public async Task Defaults_AllowTwoHundredSessions_AndFivePerClientAddress()
    {
        var options = await Bind();
        Assert.Equal(200, options.MaxActiveSessions);
        Assert.Equal(5, options.MaxSessionsPerClientAddress);
    }

    [Theory]
    [InlineData(nameof(GuestSessionOptions.MaxActiveSessions), "0")]
    [InlineData(nameof(GuestSessionOptions.MaxActiveSessions), "-1")]
    [InlineData(nameof(GuestSessionOptions.MaxActiveSessions), "100001")]
    [InlineData(nameof(GuestSessionOptions.MaxSessionsPerClientAddress), "0")]
    [InlineData(nameof(GuestSessionOptions.MaxSessionsPerClientAddress), "201")]
    [InlineData(nameof(GuestSessionOptions.MaxConcurrentPreparations), "0")]
    [InlineData(nameof(GuestSessionOptions.MaxConcurrentPreparations), "-1")]
    [InlineData(nameof(GuestSessionOptions.MaxConcurrentPreparations), "65")]
    [InlineData(nameof(GuestSessionOptions.MaxWaitingPreparations), "-1")]
    [InlineData(nameof(GuestSessionOptions.MaxWaitingPreparations), "1001")]
    [InlineData(nameof(GuestSessionOptions.PreparationWaitSeconds), "-1")]
    [InlineData(nameof(GuestSessionOptions.PreparationWaitSeconds), "61")]
    public Task InvalidValues_AreRejected(string key, string value) =>
        Assert.ThrowsAsync<OptionsValidationException>(() => Bind((key, value)));
}