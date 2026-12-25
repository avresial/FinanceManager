using FinanceManager.Application.Shared.Ai;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Shared.Ai.Entities;
using FinanceManager.Domain.Shared.Ai.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FinanceManager.Infrastructure.Shared.Ai;

internal sealed class AiConfigurationService(
    IServiceScopeFactory scopeFactory,
    IOptions<OpenRouterOptions> openRouterDefaults,
    IOptions<OllamaOptions> ollamaDefaults,
    IOptions<LmStudioOptions> lmStudioDefaults,
    IOptions<GitHubModelsOptions> gitHubModelsDefaults,
    IOptions<List<AiProviderFallbackStrategyOption>> fallbackStrategyDefaults) : IAiConfigurationService
{
    private volatile ConfigurationSnapshot? _cache;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async ValueTask<AiProviderConfiguration> GetProviderAsync(string providerName, CancellationToken ct = default)
    {
        var snapshot = await GetCachedAsync(ct);
        return snapshot.Providers.FirstOrDefault(p =>
            p.ProviderName.Equals(providerName, StringComparison.OrdinalIgnoreCase))
            ?? BuildDefault(providerName);
    }

    public async ValueTask<IReadOnlyList<AiFallbackEntry>> GetFallbackEntriesAsync(CancellationToken ct = default)
    {
        var snapshot = await GetCachedAsync(ct);

        if (snapshot.Fallback.Count > 0)
            return snapshot.Fallback;

        // No DB entries yet — convert appsettings defaults so AI works out of the box
        var defaultStrategy = (fallbackStrategyDefaults.Value ?? [])
            .FirstOrDefault(s => s.Name.Equals("default", StringComparison.OrdinalIgnoreCase))
            ?? (fallbackStrategyDefaults.Value ?? []).FirstOrDefault();

        if (defaultStrategy is null)
            return [];

        return defaultStrategy.Providers
            .Where(p => !string.IsNullOrWhiteSpace(p.Provider))
            .Select((p, i) => new AiFallbackEntry
            {
                ProviderName = p.Provider.Trim(),
                Model = p.Model.Trim(),
                Order = i,
            })
            .ToList();
    }

    public async ValueTask<IReadOnlyList<AiProviderConfiguration>> GetAllProvidersAsync(CancellationToken ct = default) =>
        (await GetCachedAsync(ct)).Providers.AsReadOnly();

    public async ValueTask<IReadOnlyList<AiProviderModel>> GetAllModelsAsync(CancellationToken ct = default) =>
        (await GetCachedAsync(ct)).Models.AsReadOnly();

    public Task SaveProviderAsync(AiProviderConfiguration config, CancellationToken ct = default) =>
        SaveAsync(repo => repo.SaveProviderAsync(config, ct));

    public Task SaveFallbackEntriesAsync(IReadOnlyList<AiFallbackEntry> entries, CancellationToken ct = default) =>
        SaveAsync(repo => repo.SaveFallbackEntriesAsync([.. entries], ct));

    public Task AddModelAsync(AiProviderModel model, CancellationToken ct = default) =>
        SaveAsync(repo => repo.AddModelAsync(model, ct));

    public Task UpdateModelAsync(AiProviderModel model, CancellationToken ct = default) =>
        SaveAsync(repo => repo.UpdateModelAsync(model, ct));

    public Task DeleteModelAsync(int modelId, CancellationToken ct = default) =>
        SaveAsync(repo => repo.DeleteModelAsync(modelId, ct));

    private async Task SaveAsync(Func<IAiProviderConfigRepository, Task> save)
    {
        await MainDatabase.RunAsync(async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IAiProviderConfigRepository>();
            await save(repo);
            return true;
        });
        await InvalidateCacheAsync();
    }

    private async Task<ConfigurationSnapshot> GetCachedAsync(CancellationToken ct)
    {
        var cached = _cache;
        if (cached is not null)
            return cached;

        await _lock.WaitAsync(ct);
        try
        {
            return _cache ??= await LoadAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private Task<ConfigurationSnapshot> LoadAsync(CancellationToken ct) =>
        MainDatabase.RunAsync(async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IAiProviderConfigRepository>();
            return new ConfigurationSnapshot(
                await repo.GetProvidersAsync(ct),
                await repo.GetFallbackEntriesAsync(ct),
                await repo.GetAllModelsAsync(ct));
        });

    // A committed save must clear the cache even when the request is cancelled.
    private async Task InvalidateCacheAsync()
    {
        await _lock.WaitAsync(CancellationToken.None);
        try { _cache = null; }
        finally { _lock.Release(); }
    }

    private sealed record ConfigurationSnapshot(
        List<AiProviderConfiguration> Providers,
        List<AiFallbackEntry> Fallback,
        List<AiProviderModel> Models);

    // What applies to a provider nobody has saved yet. It is off, because only saved providers are asked for an answer
    // (see FallbackChatClient); turning it on saves it.
    private AiProviderConfiguration BuildDefault(string providerName) => providerName switch
    {
        "OpenRouter" => new AiProviderConfiguration
        {
            ProviderName = "OpenRouter",
            BaseUrl = openRouterDefaults.Value.BaseUrl,
            ApiKey = openRouterDefaults.Value.ApiKey,
            RequestTimeoutSeconds = openRouterDefaults.Value.RequestTimeoutSeconds,
            IsEnabled = false,
        },
        "LmStudio" => new AiProviderConfiguration
        {
            ProviderName = "LmStudio",
            BaseUrl = lmStudioDefaults.Value.BaseUrl,
            ApiKey = lmStudioDefaults.Value.ApiKey,
            RequestTimeoutSeconds = lmStudioDefaults.Value.RequestTimeoutSeconds,
            IsEnabled = false,
        },
        "Ollama" => new AiProviderConfiguration
        {
            ProviderName = "Ollama",
            BaseUrl = ollamaDefaults.Value.BaseUrl,
            RequestTimeoutSeconds = 180,
            IsEnabled = false,
        },
        "GitHub" => new AiProviderConfiguration
        {
            ProviderName = "GitHub",
            BaseUrl = gitHubModelsDefaults.Value.BaseUrl,
            ApiKey = gitHubModelsDefaults.Value.ApiKey,
            RequestTimeoutSeconds = gitHubModelsDefaults.Value.RequestTimeoutSeconds,
            IsEnabled = false,
        },
        _ => new AiProviderConfiguration { ProviderName = providerName, IsEnabled = false },
    };
}