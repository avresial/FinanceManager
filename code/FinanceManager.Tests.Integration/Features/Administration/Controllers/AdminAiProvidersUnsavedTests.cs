using FinanceManager.Domain.Administration;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Tests.Integration.Shared;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Administration.Controllers;

[Trait("Category", "Integration")]
public class AdminAiProvidersUnsavedTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    [Fact]
    public async Task NeverSavedProvider_IsOffUntilItIsTurnedOn()
    {
        Authorize("admin", 1, UserRole.Admin);

        var ollama = await GetOllama();
        Assert.False(ollama.IsEnabled);

        var response = await Client.PutAsJsonAsync("api/admin/ai-providers/Ollama",
            new UpdateProviderRequest(ollama.BaseUrl, null, ollama.RequestTimeoutSeconds, true), TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);
        Assert.True((await GetOllama()).IsEnabled);
    }

    private async Task<AiProviderDto> GetOllama()
    {
        var configuration = await Client.GetFromJsonAsync<AiConfigurationResponse>("api/admin/ai-providers", TestContext.Current.CancellationToken);
        return configuration!.Providers.Single(provider => provider.ProviderName == "Ollama");
    }
}