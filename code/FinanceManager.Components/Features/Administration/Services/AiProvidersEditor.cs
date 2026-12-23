using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;

namespace FinanceManager.Components.Features.Administration.Services;

/// <summary>
/// Changes the AI providers and saves every change. Most changes show on the board at once and are saved after; saves
/// run one at a time, in the order the user made the changes, so a slow one cannot overtake a later one. When a save
/// fails, the board goes back to what is saved.
/// </summary>
public sealed class AiProvidersEditor(AdminAiProvidersHttpClient api, AiProvidersBoard board)
{
    private const string _nothingChanged = "Not saved. Nothing has changed. Try again.";
    private const string _orderRestored = "Not saved. The last saved order is back. Try again.";

    private readonly SemaphoreSlim _turn = new(1, 1);
    private IReadOnlyList<AiModelKey> _savedOrder = board.Order;
    private int _waitingOrderSaves;

    public AiProvidersBoard Board => board;

    /// <summary>Puts a model in a place of the order; past the ends counts as the end. Null when it is there already.</summary>
    public AiChange? Move(AiModelKey key, int place)
    {
        var before = board.Order;
        var after = AiProvidersBoard.Move(before, key, place);
        if (after.SequenceEqual(before)) return null;

        board.Order = after;
        var message = board.NumberOf(key) is int number ? $"{key.Model} moved to place {number}." : $"{key.Model} moved.";
        return new(message, SaveOrderAsync, () => RestoreOrder(before));
    }

    /// <summary>Puts a model at the end of the order. One that is switched off is turned on, or it would be skipped.</summary>
    public AiChange? AddToOrder(AiModelKey key)
    {
        if (board.PlaceOf(key) >= 0) return null;

        var before = board.Order;
        var turnedOn = SwitchedOff(key);
        turnedOn.ForEach(stored => stored.IsEnabled = true);
        board.Order = [.. before, key];
        return new($"{key.Model} added to the order.",
            () => InTurnAsync(async () =>
            {
                if (board.PlaceOf(key) < 0) board.Order = [.. board.Order, key];
                if (await TrySendModelsAsync(key, turnedOn, isEnabled: true) && await TrySendAsync(() => SendOrderAsync(board.Order))) return null;
                return RestoreSavedOrder();
            }),
            () => UndoAddToOrder(key, before, turnedOn));
    }

    /// <summary>Like <see cref="AddToOrder"/>, but saves first and shows after. Null when it was not saved.</summary>
    public Task<AiChange?> SaveToOrderAsync(AiModelKey key) => InTurnAsync<AiChange?>(async () =>
    {
        var before = board.Order;
        var turnedOn = SwitchedOff(key);
        try
        {
            foreach (var stored in turnedOn)
                await SendModelAsync(key.Provider, stored, isEnabled: true);
            IReadOnlyList<AiModelKey> after = [.. before, key];
            await SendOrderAsync(after);
            // Rows can have been moved while this was being saved.
            if (board.PlaceOf(key) < 0) board.Order = [.. board.Order, key];
            return new($"{key.Model} added to the order.", AlreadySavedAsync, () => UndoAddToOrder(key, before, turnedOn));
        }
        catch (Exception)
        {
            return null;
        }
    });

    /// <summary>Takes a model out of the order. Its provider keeps it. Null for the only model.</summary>
    public AiChange? RemoveFromOrder(AiModelKey key)
    {
        if (board.PlaceOf(key) < 0 || board.IsOnlyModelInOrder(key)) return null;

        var before = board.Order;
        var provider = board.ProviderOf(key);
        // A model from the app settings is stored with its provider first, or it would be gone.
        var unstored = provider?.StoredAs(key.Model).Count == 0 ? new AiStoredModel(AiStoredModel.UnknownId, key.Model, true) : null;
        if (unstored is not null) provider!.Models.Add(unstored);
        board.Order = [.. before.Where(other => other != key)];
        return new($"{key.Model} removed from the order.",
            unstored is null ? SaveOrderAsync : () => InTurnAsync(() => StoreAndSaveOrderAsync(provider!, key, unstored)),
            () => RestoreOrder(before));
    }

    /// <summary>Removes a model from its provider and from the order. Null for the only model in the order.</summary>
    public AiChange? RemoveFromProvider(AiModelKey key)
    {
        if (board.ProviderOf(key) is not AiProviderEntry provider || board.IsOnlyModelInOrder(key)) return null;

        var before = board.Order;
        var wasInOrder = board.PlaceOf(key) >= 0;
        var stored = provider.StoredAs(key.Model);
        var position = stored.Count > 0 ? provider.Models.IndexOf(stored[0]) : -1;
        provider.Models.RemoveAll(stored.Contains);
        board.Order = [.. before.Where(other => other != key)];
        return new($"{key.Model} removed from {provider.DisplayName}{(wasInOrder ? " and from the order" : null)}.",
            () => InTurnAsync(() => SaveRemovalAsync(provider, key, stored, position, wasInOrder)),
            () => UndoRemoval(provider, key, before, position, stored.Any(model => !model.IsEnabled)));
    }

    /// <summary>Stores a new model with its provider; it is not in the order yet. Null when it was not saved.</summary>
    public async Task<AiChange?> AddModelAsync(AiModelKey key)
    {
        if (board.ProviderOf(key) is not AiProviderEntry provider) return null;
        if (!await InTurnAsync(async () => await TrySendAsync(() => api.AddModelAsync(provider.Name, new AddModelRequest(key.Model)))))
            return null;

        provider.Models.Add(new(AiStoredModel.UnknownId, key.Model, true));
        return new($"{key.Model} added to {provider.DisplayName}.", AlreadySavedAsync, () => Silent(RemoveFromProvider(key)));
    }

    /// <summary>Turns on a model that is in the order but switched off.</summary>
    public AiChange? TurnModelOn(AiModelKey key) => SetModelEnabled(key, SwitchedOff(key), isEnabled: true);

    public AiChange SetProviderEnabled(AiProviderEntry provider, bool isEnabled)
    {
        provider.IsEnabled = isEnabled;
        return new($"{provider.DisplayName} is {(isEnabled ? "on" : "off")}.",
            () => InTurnAsync(async () =>
            {
                // The provider may have been switched again while this waited; the later save reports for both.
                if (provider.IsEnabled != isEnabled || await TrySendAsync(() => SendProviderAsync(provider, null))) return null;
                if (provider.IsEnabled == isEnabled) provider.IsEnabled = !isEnabled;
                return $"Not saved. {provider.DisplayName} is still {(isEnabled ? "off" : "on")}. Try again.";
            }),
            () => Silent(SetProviderEnabled(provider, !isEnabled)));
    }

    /// <summary>Saves the settings of a provider. Null when they were not saved.</summary>
    /// <param name="newApiKey">Null keeps the saved key.</param>
    public async Task<AiChange?> SaveSettingsAsync(AiProviderEntry provider, string baseUrl, string? newApiKey, int timeoutSeconds)
    {
        var before = (provider.BaseUrl, provider.RequestTimeoutSeconds);
        var saved = await InTurnAsync(() => TrySendAsync(async () =>
        {
            await api.UpdateProviderAsync(provider.Name, new(baseUrl, newApiKey, timeoutSeconds, provider.IsEnabled));
            (provider.BaseUrl, provider.RequestTimeoutSeconds) = (baseUrl, timeoutSeconds);
            provider.HasApiKey |= newApiKey is not null;
        }));
        if (!saved) return null;

        // The browser never sees a saved key, so a replaced one cannot be put back.
        return new($"{provider.DisplayName} saved.", AlreadySavedAsync, newApiKey is null ? () => RestoreSettings(provider, before) : null);
    }

    private static Task<string?> AlreadySavedAsync() => Task.FromResult<string?>(null);

    // Undoing needs no message: the page shows the old state again.
    private static AiChange? Silent(AiChange? change) => change is null ? null : change with { Message = null };

    private AiChange RestoreOrder(IReadOnlyList<AiModelKey> order)
    {
        board.Order = order;
        return new(null, SaveOrderAsync);
    }

    private AiChange UndoAddToOrder(AiModelKey key, IReadOnlyList<AiModelKey> before, List<AiStoredModel> turnedOn)
    {
        board.Order = before;
        turnedOn.ForEach(stored => stored.IsEnabled = false);
        return new(null, () => InTurnAsync(async () =>
        {
            board.Order = before;
            if (!await TrySendAsync(() => SendOrderAsync(before))) return RestoreSavedOrder();
            await TrySendModelsAsync(key, turnedOn, isEnabled: false);
            return null;
        }));
    }

    private AiChange? UndoRemoval(AiProviderEntry provider, AiModelKey key, IReadOnlyList<AiModelKey> before, int position, bool wasOff)
    {
        // The removal may have been saved only in part, so this puts back what is missing now.
        var missing = position >= 0 && provider.StoredAs(key.Model).Count == 0 ? new AiStoredModel(AiStoredModel.UnknownId, key.Model, !wasOff) : null;
        var leftOrder = before.Contains(key) && board.PlaceOf(key) < 0;
        if (missing is null && !leftOrder) return null;

        if (missing is not null) provider.Models.Insert(Math.Min(position, provider.Models.Count), missing);
        if (leftOrder) board.Order = before;
        return new(null, () => InTurnAsync(async () =>
        {
            if (leftOrder) board.Order = before;
            if (missing is not null && !await TrySendAsync(() => api.AddModelAsync(provider.Name, new AddModelRequest(key.Model))))
            {
                provider.Models.Remove(missing);
                board.Order = _savedOrder;
                return $"Not saved. {key.Model} is still removed. Try again.";
            }

            // A model is stored switched on.
            if (missing is not null && wasOff && !await TrySendAsync(() => SendModelAsync(provider.Name, missing, isEnabled: false)))
                missing.IsEnabled = true;
            if (!leftOrder || await TrySendAsync(() => SendOrderAsync(board.Order))) return null;
            board.Order = _savedOrder;
            return $"{key.Model} is back with {provider.DisplayName}, but not in the order. Add it to the order again.";
        }));
    }

    private AiChange RestoreSettings(AiProviderEntry provider, (string BaseUrl, int TimeoutSeconds) settings)
    {
        var replaced = (provider.BaseUrl, provider.RequestTimeoutSeconds);
        (provider.BaseUrl, provider.RequestTimeoutSeconds) = settings;
        return new(null, () => InTurnAsync(async () =>
        {
            if (await TrySendAsync(() => SendProviderAsync(provider, null))) return null;
            (provider.BaseUrl, provider.RequestTimeoutSeconds) = replaced;
            return _nothingChanged;
        }));
    }

    private AiChange? SetModelEnabled(AiModelKey key, List<AiStoredModel> models, bool isEnabled)
    {
        if (models.Count == 0) return null;

        models.ForEach(stored => stored.IsEnabled = isEnabled);
        return new($"{key.Model} is {(isEnabled ? "on" : "off")}.",
            () => InTurnAsync(async () => await TrySendModelsAsync(key, models, isEnabled) ? null : _nothingChanged),
            () => Silent(SetModelEnabled(key, models, !isEnabled)));
    }

    private List<AiStoredModel> SwitchedOff(AiModelKey key) =>
        [.. board.ProviderOf(key)?.StoredAs(key.Model).Where(stored => !stored.IsEnabled) ?? []];

    // Several quick moves need only the newest order: a save that others are waiting behind leaves it to them.
    private async Task<string?> SaveOrderAsync()
    {
        _waitingOrderSaves++;
        await _turn.WaitAsync();
        _waitingOrderSaves--;
        try
        {
            if (_waitingOrderSaves > 0 || await TrySendAsync(() => SendOrderAsync(board.Order))) return null;
            // A newer order arrived meanwhile. It is saved next, and tells whether that worked.
            if (_waitingOrderSaves > 0) return null;
            return RestoreSavedOrder();
        }
        finally
        {
            _turn.Release();
        }
    }

    private string RestoreSavedOrder()
    {
        board.Order = _savedOrder;
        return _orderRestored;
    }

    private async Task<string?> StoreAndSaveOrderAsync(AiProviderEntry provider, AiModelKey key, AiStoredModel unstored)
    {
        LeaveOrder(key);
        if (!await TrySendAsync(() => api.AddModelAsync(provider.Name, new AddModelRequest(unstored.Name))))
            provider.Models.Remove(unstored);
        else if (await TrySendAsync(() => SendOrderAsync(board.Order)))
            return null;

        return RestoreSavedOrder();
    }

    private async Task<string?> SaveRemovalAsync(AiProviderEntry provider, AiModelKey key, List<AiStoredModel> stored, int position, bool wasInOrder)
    {
        LeaveOrder(key);
        // The order goes first: a model that is still in it could be asked although its provider no longer has it.
        if (wasInOrder && !await TrySendAsync(() => SendOrderAsync(board.Order)))
        {
            board.Order = _savedOrder;
            PutBack(stored);
            return _nothingChanged;
        }

        for (var i = 0; i < stored.Count; i++)
        {
            var model = stored[i];
            if (await TrySendAsync(() => DeleteModelAsync(provider.Name, model))) continue;
            PutBack(stored[i..]);
            return wasInOrder
                ? $"{key.Model} left the order, but it is still with {provider.DisplayName}. Try to remove it again."
                : _nothingChanged;
        }

        return null;

        void PutBack(List<AiStoredModel> models)
        {
            if (models.Count > 0) provider.Models.InsertRange(Math.Min(position, provider.Models.Count), models);
        }
    }

    // An earlier save that failed while this one waited has put back the saved order, with this model in it.
    private void LeaveOrder(AiModelKey key) => board.Order = [.. board.Order.Where(other => other != key)];

    private async Task<bool> TrySendModelsAsync(AiModelKey key, List<AiStoredModel> models, bool isEnabled)
    {
        for (var i = 0; i < models.Count; i++)
        {
            var model = models[i];
            if (await TrySendAsync(() => SendModelAsync(key.Provider, model, isEnabled))) continue;
            models[i..].ForEach(unsaved => unsaved.IsEnabled = !isEnabled);
            return false;
        }

        return true;
    }

    private async Task SendOrderAsync(IReadOnlyList<AiModelKey> order)
    {
        await api.UpdateFallbackAsync(new([.. order.Select((key, i) => new AiFallbackEntryDto(key.Provider, key.Model, i))]));
        _savedOrder = order;
    }

    private Task SendProviderAsync(AiProviderEntry provider, string? newApiKey) => api.UpdateProviderAsync(provider.Name,
        new(provider.BaseUrl, newApiKey, provider.RequestTimeoutSeconds, provider.IsEnabled));

    private async Task SendModelAsync(string providerName, AiStoredModel model, bool isEnabled)
    {
        await FindIdAsync(providerName, model);
        await api.UpdateModelAsync(providerName, model.Id, new(model.Name, isEnabled));
        model.IsEnabled = isEnabled;
    }

    private async Task DeleteModelAsync(string providerName, AiStoredModel model)
    {
        await FindIdAsync(providerName, model);
        await api.DeleteModelAsync(providerName, model.Id);
    }

    // Adding a model does not return its id, and the API ignores a wrong one without an error.
    private async Task FindIdAsync(string providerName, AiStoredModel model)
    {
        if (model.Id != AiStoredModel.UnknownId) return;
        var configuration = await api.GetConfigurationAsync();
        model.Id = configuration!.Providers.Single(provider => provider.ProviderName == providerName).Models
            .Where(stored => stored.ModelName.Equals(model.Name, StringComparison.OrdinalIgnoreCase))
            .Max(stored => stored.Id);
    }

    private async Task<T> InTurnAsync<T>(Func<Task<T>> work)
    {
        await _turn.WaitAsync();
        try
        {
            return await work();
        }
        finally
        {
            _turn.Release();
        }
    }

    private static async Task<bool> TrySendAsync(Func<Task> send)
    {
        try
        {
            await send();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}