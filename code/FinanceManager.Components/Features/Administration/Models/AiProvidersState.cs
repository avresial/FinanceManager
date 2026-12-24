namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>The answer order and the providers with their models at one moment. Every change makes a new one.</summary>
public sealed record AiProvidersState(IReadOnlyList<AiModelKey> Order, IReadOnlyList<AiProviderDto> Providers)
{
    public AiProviderDto? Find(string provider) =>
        Providers.FirstOrDefault(dto => dto.ProviderName.Equals(provider, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the provider has the model. The API accepts a name twice, so it can be stored more than once.</summary>
    public bool Has(AiModelKey key) => Find(key.Provider)?.Models.Any(model => Is(model, key)) == true;

    public bool IsOff(AiModelKey key) => Find(key.Provider)?.Models.Any(model => Is(model, key) && !model.IsEnabled) == true;

    public AiProvidersState With(string provider, Func<AiProviderDto, AiProviderDto> change) =>
        this with { Providers = [.. Providers.Select(dto => dto == Find(provider) ? change(dto) : dto)] };

    public AiProvidersState WithModel(AiModelKey key, bool isEnabled, int position = int.MaxValue) => Has(key) ? this : With(key.Provider, dto =>
    {
        // The API does not return the id of a new model; it is looked up when it is needed.
        List<AiProviderModelDto> models = [.. dto.Models];
        models.Insert(Math.Min(position, models.Count), new(0, key.Model, isEnabled));
        return dto with { Models = models };
    });

    public AiProvidersState WithoutModel(AiModelKey key) =>
        With(key.Provider, dto => dto with { Models = [.. dto.Models.Where(model => !Is(model, key))] });

    public AiProvidersState WithEnabled(AiModelKey key, bool isEnabled) => With(key.Provider,
        dto => dto with { Models = [.. dto.Models.Select(model => Is(model, key) ? model with { IsEnabled = isEnabled } : model)] });

    public AiProvidersState InOrder(AiModelKey key, int place = int.MaxValue) => Order.Contains(key) ? this
        : this with { Order = AiProvidersBoard.Move([.. Order, key], key, place) };

    public AiProvidersState OutOfOrder(AiModelKey key) => this with { Order = [.. Order.Where(other => other != key)] };

    public static bool Is(AiProviderModelDto model, AiModelKey key) =>
        model.ModelName.Trim().Equals(key.Model, StringComparison.OrdinalIgnoreCase);
}