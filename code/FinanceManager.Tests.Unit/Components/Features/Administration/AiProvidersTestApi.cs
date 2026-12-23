using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Administration;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration;

/// <summary>Answers like the admin AI providers API and keeps what was saved, with invented data.</summary>
internal sealed class AiProvidersTestApi : HttpMessageHandler
{
    private const string _root = "/api/admin/ai-providers";
    private int _nextId = 100;

    public Dictionary<string, AiProviderDto> Providers { get; } = new[]
    {
        Provider("OpenRouter", "OpenRouter", hasApiKey: true, "vendor/alpha", "vendor/beta", "vendor/gamma"),
        Provider("GitHub", "GitHub Models", hasApiKey: false, "hub-one"),
        Provider("Ollama", "Ollama", hasApiKey: false) with { IsEnabled = false },
        Provider("LmStudio", "LM Studio", hasApiKey: true, "local-one"),
    }.ToDictionary(provider => provider.ProviderName);

    public List<string> Order { get; set; } = ["LmStudio>local-one", "OpenRouter>vendor/alpha", "GitHub>hub-one"];

    /// <summary>Every request except reading, as "METHOD path".</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Requests that fail, by "METHOD path".</summary>
    public Func<string, bool> Fails { get; set; } = _ => false;

    /// <summary>Whether reading the configuration fails.</summary>
    public bool FailsToRead { get; set; }

    /// <summary>Requests that are saved although their answer gets lost, by "METHOD path".</summary>
    public Func<string, bool> LosesAnswer { get; set; } = _ => false;

    /// <summary>What every saving request waits for.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    public UpdateProviderRequest? LastProviderRequest { get; private set; }

    public AiConfigurationResponse Configuration => new(
        [.. Providers.Values],
        [.. Order.Select((entry, i) => new AiFallbackEntryDto(entry.Split('>')[0], entry.Split('>')[1], i))]);

    public AdminAiProvidersHttpClient CreateClient() => new(new HttpClient(this) { BaseAddress = new("http://localhost/") });

    public IEnumerable<string> ModelsOf(string provider) => Providers[provider].Models.Select(model => model.ModelName);

    public void Change(string provider, Func<AiProviderDto, AiProviderDto> change) => Providers[provider] = change(Providers[provider]);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Get)
            return FailsToRead ? new(HttpStatusCode.ServiceUnavailable) : new(HttpStatusCode.OK) { Content = JsonContent.Create(Configuration) };

        var path = request.RequestUri!.AbsolutePath[_root.Length..].Trim('/');
        var name = $"{request.Method} {path}";
        Requests.Add(name);
        await Gate;
        if (Fails(name)) return new(HttpStatusCode.InternalServerError);

        await SaveAsync(request, path.Split('/'), cancellationToken);
        return new(LosesAnswer(name) ? HttpStatusCode.GatewayTimeout : HttpStatusCode.NoContent);
    }

    private async Task SaveAsync(HttpRequestMessage request, string[] path, CancellationToken cancellationToken)
    {
        if (path is ["fallback"])
        {
            var order = await request.Content!.ReadFromJsonAsync<UpdateFallbackRequest>(cancellationToken);
            Order = [.. order!.Entries.Select(entry => $"{entry.ProviderName}>{entry.Model}")];
            return;
        }

        if (path is [var provider])
        {
            LastProviderRequest = await request.Content!.ReadFromJsonAsync<UpdateProviderRequest>(cancellationToken);
            var (baseUrl, apiKey, timeout, isEnabled) = LastProviderRequest!;
            Change(provider, dto => dto with
            {
                BaseUrl = baseUrl,
                HasApiKey = dto.HasApiKey || !string.IsNullOrEmpty(apiKey),
                RequestTimeoutSeconds = timeout,
                IsEnabled = isEnabled,
            });
            return;
        }

        var id = path.Length > 2 ? int.Parse(path[2]) : 0;
        if (request.Method == HttpMethod.Post)
        {
            var added = await request.Content!.ReadFromJsonAsync<AddModelRequest>(cancellationToken);
            Change(path[0], dto => dto with { Models = [.. dto.Models, new(_nextId++, added!.ModelName, true)] });
        }
        else if (request.Method == HttpMethod.Delete)
        {
            Change(path[0], dto => dto with { Models = [.. dto.Models.Where(model => model.Id != id)] });
        }
        else
        {
            var updated = await request.Content!.ReadFromJsonAsync<UpdateModelRequest>(cancellationToken);
            Change(path[0], dto => dto with { Models = [.. dto.Models.Select(model => model.Id == id ? new(id, updated!.ModelName, updated.IsEnabled) : model)] });
        }
    }

    private static AiProviderDto Provider(string name, string displayName, bool hasApiKey, params string[] models) =>
        new(name, displayName, "", $"https://docs.example.test/{name}", $"https://{name.ToLowerInvariant()}.example.test/v1", hasApiKey, 180, true,
            [.. models.Select((model, i) => new AiProviderModelDto(name.Length * 1000 + i, model, true))]);
}