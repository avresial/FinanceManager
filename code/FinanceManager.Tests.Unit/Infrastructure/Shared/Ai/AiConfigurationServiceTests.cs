using FinanceManager.Api.Features.Administration.Controllers;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Administration;
using FinanceManager.Domain.Shared.Ai.Entities;
using FinanceManager.Domain.Shared.Ai.Repositories;
using FinanceManager.Infrastructure.Shared.Ai;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Infrastructure.Shared.Ai;

[Trait("Category", "Unit")]
public class AiConfigurationServiceTests
{
    private const string _configuredKey = "invented-configured-key";

    private readonly List<AiProviderConfiguration> _stored = [];
    private readonly AiConfigurationService _service;

    public AiConfigurationServiceTests()
    {
        var repository = new Mock<IAiProviderConfigRepository>();
        repository.Setup(x => x.GetProvidersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. _stored]);
        repository.Setup(x => x.GetFallbackEntriesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        repository.Setup(x => x.GetAllModelsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        repository.Setup(x => x.SaveProviderAsync(It.IsAny<AiProviderConfiguration>(), It.IsAny<CancellationToken>()))
            .Callback<AiProviderConfiguration, CancellationToken>((config, _) => _stored.Add(config))
            .Returns(Task.CompletedTask);
        var services = new ServiceCollection().AddScoped(_ => repository.Object).BuildServiceProvider();
        _service = new(
            services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new OpenRouterOptions { ApiKey = _configuredKey, BaseUrl = "https://openrouter.example.test" }),
            Options.Create(new OllamaOptions()),
            Options.Create(new LmStudioOptions()),
            Options.Create(new GitHubModelsOptions()),
            Options.Create(new List<AiProviderFallbackStrategyOption>()));
    }

    [Theory]
    [InlineData("OpenRouter")]
    [InlineData("GitHub")]
    [InlineData("Ollama")]
    [InlineData("LmStudio")]
    [InlineData("Unknown")]
    public async Task GetProvider_NeverSaved_IsOff(string provider) =>
        Assert.False((await _service.GetProviderAsync(provider, TestContext.Current.CancellationToken)).IsEnabled);

    [Fact]
    public async Task GetProvider_NeverSaved_StillHasTheConfiguredKey() =>
        Assert.Equal(_configuredKey, (await _service.GetProviderAsync("OpenRouter", TestContext.Current.CancellationToken)).ApiKey);

    [Fact]
    public async Task Controller_NeverSavedProvider_IsOffAndItsKeyStaysOnTheServer()
    {
        var response = await GetConfiguration();

        Assert.All(response.Providers, provider => Assert.False(provider.IsEnabled));
        Assert.True(response.Providers.Single(provider => provider.ProviderName == "OpenRouter").HasApiKey);
        Assert.DoesNotContain(_configuredKey, JsonSerializer.Serialize(response));
    }

    [Fact]
    public async Task Controller_TurningANeverSavedProviderOn_SavesItWithTheConfiguredKey()
    {
        var result = await new AdminAiProvidersController(_service).UpdateProvider("OpenRouter",
            new("https://openrouter.example.test", null, 180, true), TestContext.Current.CancellationToken);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(_configuredKey, Assert.Single(_stored).ApiKey);
        Assert.True((await GetConfiguration()).Providers.Single(provider => provider.ProviderName == "OpenRouter").IsEnabled);
    }

    private async Task<AiConfigurationResponse> GetConfiguration()
    {
        var result = await new AdminAiProvidersController(_service).GetConfiguration(TestContext.Current.CancellationToken);
        return Assert.IsType<AiConfigurationResponse>(Assert.IsType<OkObjectResult>(result).Value);
    }
}