namespace FinanceManager.Components.Features.Administration.Models;

/// <summary>
/// The rules of the AI providers page: which models are in the answer order, in which place, and which of them can
/// answer. It holds what the page shows; <c>AiProvidersEditor</c> saves it.
/// </summary>
public sealed class AiProvidersBoard
{
    private (AiModelKey Key, int Place)? _dragged;

    public AiProvidersBoard(AiConfigurationResponse configuration)
    {
        Providers = [.. configuration.Providers.Select(dto => new AiProviderEntry(dto))];
        // The old page accepted the same model twice; only its first place matters. An entry without a model cannot
        // answer, and the API refuses it.
        IReadOnlyList<AiModelKey> order = [.. configuration.FallbackEntries
            .OrderBy(entry => entry.Order)
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Model))
            .Select(entry => new AiModelKey(ProviderNameOf(entry.ProviderName.Trim()), entry.Model.Trim()))
            .Distinct()];
        State = new(order, configuration.Providers);
    }

    /// <summary>What the page shows: what is saved, and the changes that are still being saved.</summary>
    public AiProvidersState State
    {
        get;
        set
        {
            field = value;
            foreach (var provider in Providers) provider.Dto = value.Find(provider.Name)!;
        }
    }

    public IReadOnlyList<AiProviderEntry> Providers { get; }

    public IReadOnlyList<AiModelKey> Order => State.Order;

    /// <summary>The order on the page: while a row is dragged, the one a drop would give.</summary>
    public IReadOnlyList<AiModelKey> Shown => _dragged is (AiModelKey key, int place) ? Move(Order, key, place) : Order;

    public bool HasAnswer => Order.Any(CanAnswer);

    /// <summary>The API refuses an empty order, so its only model has to stay.</summary>
    public bool IsOnlyModelInOrder(AiModelKey key) => Shown.Count == 1 && PlaceOf(key) == 0;

    public AiProviderEntry? ProviderOf(AiModelKey key) => FindProvider(key.Provider);

    public AiProviderEntry? FindProvider(string name) =>
        Providers.FirstOrDefault(provider => provider.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public string DisplayNameOf(AiModelKey key) => ProviderOf(key)?.DisplayName ?? key.Provider;

    /// <summary>The zero-based place in the order, or -1.</summary>
    public int PlaceOf(AiModelKey key) => IndexOf(Shown, key);

    /// <summary>The number shown for a model. A skipped model is never asked, so it has none and the others move up.</summary>
    public int? NumberOf(AiModelKey key)
    {
        var place = PlaceOf(key);
        return place < 0 || IsSkipped(key) ? null : Shown.Take(place + 1).Count(other => !IsSkipped(other));
    }

    /// <summary>The number the next model of this provider would get at the end of the order.</summary>
    public int? NextNumberFor(AiProviderEntry provider) =>
        provider.IsEnabled ? Shown.Count(key => !IsSkipped(key)) + 1 : null;

    public bool IsModelOff(AiModelKey key) => State.IsOff(key);

    public bool IsSkipped(AiModelKey key) => ProviderOf(key) is not { IsEnabled: true } || IsModelOff(key);

    public bool CanAnswer(AiModelKey key) => !IsSkipped(key) && ProviderOf(key) is { LacksApiKey: false };

    /// <summary>
    /// The models listed with a provider. An order from the app settings names models that are not stored with a
    /// provider; they are listed all the same.
    /// </summary>
    public IReadOnlyList<AiModelKey> ModelsOf(AiProviderEntry provider) =>
        [.. provider.Dto.Models.Select(stored => new AiModelKey(provider.Name, stored.ModelName.Trim()))
            .Concat(Order.Where(key => ProviderOf(key) == provider))
            .Distinct()];

    /// <summary>The provider's models that are not in the order.</summary>
    public IReadOnlyList<AiModelKey> FreeModelsOf(AiProviderEntry provider) =>
        [.. ModelsOf(provider).Where(key => PlaceOf(key) < 0)];

    /// <summary>The provider the form for adding a model starts with: one that could answer, if there is any.</summary>
    public AiProviderEntry? SuggestProvider() =>
        Providers.FirstOrDefault(provider => provider is { IsEnabled: true, LacksApiKey: false } && FreeModelsOf(provider).Count > 0)
        ?? Providers.FirstOrDefault(provider => FreeModelsOf(provider).Count > 0)
        ?? Providers.FirstOrDefault();

    /// <summary>The order with one model moved to a place; past the ends counts as the end.</summary>
    public static IReadOnlyList<AiModelKey> Move(IReadOnlyList<AiModelKey> order, AiModelKey key, int place)
    {
        var from = IndexOf(order, key);
        if (from < 0) return order;
        List<AiModelKey> moved = [.. order];
        moved.RemoveAt(from);
        moved.Insert(Math.Clamp(place, 0, moved.Count), order[from]);
        return moved;
    }

    /// <summary>Shows a dragged model in the place it would get, without changing the order.</summary>
    public void Preview(AiModelKey key, int place) => _dragged = (key, place);

    /// <summary>Ends a drag and returns the place of the dropped model.</summary>
    public int EndPreview(AiModelKey key)
    {
        var place = PlaceOf(key);
        _dragged = null;
        return place;
    }

    private string ProviderNameOf(string name) => FindProvider(name)?.Name ?? name;

    private static int IndexOf(IReadOnlyList<AiModelKey> order, AiModelKey key)
    {
        for (var i = 0; i < order.Count; i++)
            if (order[i] == key) return i;
        return -1;
    }
}