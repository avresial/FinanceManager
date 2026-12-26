using FinanceManager.Api;
using FinanceManager.Api.Features.Identity.Guest;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

[Trait("Category", "Unit")]
public class GuestSessionOptionsTests
{
    private static GuestSessionOptions Bind(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(x => $"{GuestSessionOptions.SectionName}:{x.Key}", x => (string?)x.Value))
            .Build();
        var services = new ServiceCollection();
        services.AddApiBackgroundServices(configuration);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<GuestSessionOptions>>().Value;
    }

    [Fact]
    public void Defaults_AllowTwoHundredSessions() => Assert.Equal(200, Bind().MaxActiveSessions);

    [Theory]
    [InlineData(nameof(GuestSessionOptions.MaxActiveSessions), "0")]
    [InlineData(nameof(GuestSessionOptions.MaxConcurrentPreparations), "0")]
    [InlineData(nameof(GuestSessionOptions.MaxWaitingPreparations), "-1")]
    [InlineData(nameof(GuestSessionOptions.PreparationWaitSeconds), "61")]
    public void InvalidValues_AreRejected(string key, string value) =>
        Assert.Throws<OptionsValidationException>(() => Bind((key, value)));
}