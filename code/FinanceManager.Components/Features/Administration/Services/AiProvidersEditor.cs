using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;

namespace FinanceManager.Components.Features.Administration.Services;

/// <summary>
/// Changes the AI providers. The board shows what is saved plus the changes still on their way. These are saved one at
/// a time, in the order the user made them, each applied to what is saved by then. A change that cannot be saved is
/// dropped without touching the others, and Undo is a change like any other.
/// </summary>
public sealed class AiProvidersEditor(AdminAiProvidersHttpClient api, AiProvidersBoard board)
{
    private const string _nothingChanged = "Not saved. Nothing has changed.";
    private const string _orderRestored = "Not saved. The last saved order is back.";

    private readonly List<AiOperation> _pending = [];
    private AiProvidersState _saved = board.State;
    private Task _lastSave = Task.CompletedTask;
    private bool _mustReload;

    public AiProvidersBoard Board => board;

    /// <summary>Puts a model in a place of the order; past the ends counts as the end. Null when it is there already.</summary>
    public AiChange? Move(AiModelKey key, int place)
    {
        var from = board.PlaceOf(key);
        if (from < 0 || Math.Clamp(place, 0, board.Order.Count - 1) == from) return null;

        var target = Math.Clamp(place, 0, board.Order.Count - 1);
        // The number the row will show: skipped models have none, and do not count.
        var number = AiProvidersBoard.Move(board.Order, key, target).Take(target + 1).Count(other => !board.IsSkipped(other));
        return Change(board.IsSkipped(key) ? $"{key.Model} moved." : $"{key.Model} moved to place {number}.", MoveTo(place), MoveTo(from));

        AiOperation MoveTo(int target) => new(
            state => state with { Order = AiProvidersBoard.Move(state.Order, key, target) }, _ => _orderRestored)
        { IsMove = true };
    }

    /// <summary>Puts a model at the end of the order. One that is switched off is turned on, or it would be skipped.</summary>
    public AiChange AddToOrder(AiModelKey key, bool showsAtOnce = true)
    {
        var wasOff = board.IsModelOff(key);
        return Change($"{key.Model} added to the order.", new(
            state => state.WithEnabled(key, true).InOrder(key),
            state => wasOff && !state.IsOff(key) ? $"{key.Model} is on now, but it was not added to the order."
                : showsAtOnce ? _orderRestored : "Not saved. The order has not changed.")
        {
            ShowsAtOnce = showsAtOnce,
            Refuse = state => state.Order.Contains(key) ? $"{key.Model} is already in the order."
                : !state.Has(key) ? $"{board.DisplayNameOf(key)} no longer has {key.Model}."
                : null,
        }, new(
            state => (wasOff ? state.WithEnabled(key, false) : state).OutOfOrder(key),
            state => state.Order.Contains(key) ? _orderRestored : $"{key.Model} left the order, but it is still on."));
    }

    /// <summary>Takes a model out of the order. Its provider keeps it. Null for the only model.</summary>
    public AiChange? RemoveFromOrder(AiModelKey key)
    {
        var place = board.PlaceOf(key);
        if (place < 0 || board.IsOnlyModelInOrder(key)) return null;

        // A model from the app settings is stored with its provider first, or it would be gone.
        return Change($"{key.Model} removed from the order.",
            new(state => state.WithModel(key, true).OutOfOrder(key), _ => _orderRestored) { Refuse = state => RefuseOnly(state, key) },
            new(state => state.InOrder(key, place), _ => _orderRestored));
    }

    /// <summary>Removes a model from its provider and from the order. Null for the only model in the order.</summary>
    public AiChange? RemoveFromProvider(AiModelKey key)
    {
        if (board.IsOnlyModelInOrder(key)) return null;

        var provider = board.DisplayNameOf(key);
        var place = board.PlaceOf(key);
        var wasStored = board.State.Has(key);
        var wasOff = board.IsModelOff(key);
        var position = board.State.Find(key.Provider)?.Models.ToList().FindIndex(model => AiProvidersState.Is(model, key)) ?? -1;
        return Change($"{key.Model} removed from {provider}{(place >= 0 ? " and from the order" : null)}.", new(
            state => state.OutOfOrder(key).WithoutModel(key),
            state => place < 0 || state.Order.Contains(key) ? _nothingChanged
                : $"{key.Model} left the order, but it is still with {provider}. Try to remove it again.")
        { Refuse = state => RefuseOnly(state, key) }, new(
            state =>
            {
                if (wasStored) state = state.WithModel(key, !wasOff, position);
                return place >= 0 ? state.InOrder(key, place) : state;
            },
            state => wasStored && !state.Has(key) ? $"Not saved. {key.Model} is still removed."
                : place >= 0 && !state.Order.Contains(key) ? $"{key.Model} is back with {provider}, but not in the order. Add it to the order again."
                : $"{key.Model} is back, but it is on now."));
    }

    /// <summary>Stores a new model with its provider; it is not in the order yet.</summary>
    public AiChange AddModel(AiModelKey key) => Start($"{key.Model} added to {board.DisplayNameOf(key)}.",
        new(state => state.WithModel(key, true), _ => _nothingChanged) { ShowsAtOnce = false },
        () => Silent(RemoveFromProvider(key)));

    /// <summary>Turns on a model that is in the order but switched off.</summary>
    public AiChange TurnModelOn(AiModelKey key)
    {
        return Change($"{key.Model} is on.", Turn(true), Turn(false));

        AiOperation Turn(bool isEnabled) => new(state => state.WithEnabled(key, isEnabled), _ => _nothingChanged);
    }

    public AiChange SetProviderEnabled(AiProviderEntry provider, bool isEnabled)
    {
        return Change($"{provider.DisplayName} is {(isEnabled ? "on" : "off")}.", Turn(isEnabled), Turn(!isEnabled));

        AiOperation Turn(bool isOn) => new(
            state => state.With(provider.Name, dto => dto with { IsEnabled = isOn }),
            _ => $"Not saved. {provider.DisplayName} is still {(isOn ? "off" : "on")}.");
    }

    public AiChange SaveSettings(AiProviderEntry provider, AiProviderSettingsInput input)
    {
        var (baseUrl, timeout) = (provider.BaseUrl, provider.RequestTimeoutSeconds);
        var operation = Set(input.BaseUrl, input.TimeoutSeconds, $"{provider.DisplayName} was not saved.") with
        {
            ShowsAtOnce = false,
            NewApiKey = input.NewApiKey is string key ? (provider.Name, key) : null,
        };
        // The browser never sees a saved key, so a replaced one cannot be put back.
        return Start($"{provider.DisplayName} saved.", operation,
            input.NewApiKey is null ? () => Start(null, Set(baseUrl, timeout, _nothingChanged)) : null);

        AiOperation Set(string url, int seconds, string problem) => new(
            state => state.With(provider.Name, dto => dto with { BaseUrl = url, RequestTimeoutSeconds = seconds }), _ => problem);
    }

    // The API refuses an empty order.
    private static string? RefuseOnly(AiProvidersState state, AiModelKey key) =>
        state.Order.Count == 1 && state.Order[0] == key ? "Not saved. The only model in the order has to stay." : null;

    private AiChange Change(string message, AiOperation operation, AiOperation inverse) =>
        new(message, Save(operation), () => Start(null, inverse with { Undoes = operation }),
            () => Change(message, operation with { HasFailed = false }, inverse));

    private AiChange Start(string? message, AiOperation operation, Func<AiChange?>? undo = null) =>
        new(message, Save(operation), undo, () => Start(message, operation with { HasFailed = false }, undo));

    // Undoing needs no message: the page shows the old state again.
    private static AiChange? Silent(AiChange? change) => change is null ? null : change with { Message = null };

    private Task<string?> Save(AiOperation operation)
    {
        _pending.Add(operation);
        Show();
        var save = SaveAfterAsync(_lastSave, operation);
        _lastSave = save;
        return save;
    }

    private void Show() => board.State = ApplyTo(_saved, _pending.Where(operation => operation.ShowsAtOnce));

    private static AiProvidersState ApplyTo(AiProvidersState saved, IEnumerable<AiOperation> operations) =>
        operations.Where(operation => operation.Undoes is not { HasFailed: true }).Aggregate(saved, (state, next) => next.Apply(state));

    private async Task<string?> SaveAfterAsync(Task previous, AiOperation operation)
    {
        await previous;
        // Of several quick moves only the newest order is sent: a move leaves saving to the one right behind it.
        if (IsFollowedByMove()) return null;

        var count = _pending.IndexOf(operation) + 1;
        if (_mustReload) await ReloadAsync();
        var problem = operation.Refuse?.Invoke(_saved);
        // Nothing is sent while it is unknown what is stored.
        if (problem is null)
        {
            var (isSaved, reason) = _mustReload
                ? (false, null)
                : await TrySendAsync(ApplyTo(_saved, _pending[..count]), operation.NewApiKey);
            if (!isSaved)
            {
                if (IsFollowedByMove()) return null;
                problem = operation.Explain(_saved);
                if (reason is not null) problem = $"{problem} {reason}";
            }
        }

        foreach (var done in _pending[..count]) done.HasFailed = problem is not null;
        _pending.RemoveRange(0, count);
        Show();
        return problem;

        bool IsFollowedByMove() => operation.IsMove && _pending.ElementAtOrDefault(_pending.IndexOf(operation) + 1) is { IsMove: true };
    }

    // Sends what differs from the saved state and notes every step that worked. A model is stored and on before it gets
    // into the order, and out of it before it is switched off or deleted, so the order never asks for a missing one.
    private async Task<(bool IsSaved, string? Reason)> TrySendAsync(AiProvidersState target, (string Provider, string Value)? newApiKey)
    {
        try
        {
            foreach (var wanted in target.Providers)
            {
                var stored = _saved.Find(wanted.ProviderName)!;
                var key = newApiKey?.Provider == wanted.ProviderName ? newApiKey?.Value : null;
                if (key is null && wanted with { Models = stored.Models } == stored) continue;
                await api.UpdateProviderAsync(wanted.ProviderName, new(wanted.BaseUrl, key, wanted.RequestTimeoutSeconds, wanted.IsEnabled));
                _saved = _saved.With(wanted.ProviderName, dto => wanted with { Models = dto.Models, HasApiKey = dto.HasApiKey || key is not null });
            }

            foreach (var (key, model) in ModelsOf(target))
            {
                if (!_saved.Has(key))
                {
                    await api.AddModelAsync(key.Provider, new(key.Model));
                    _saved = _saved.WithModel(key, true, target.Find(key.Provider)!.Models.ToList().IndexOf(model));
                }

                if (!target.IsOff(key) && _saved.IsOff(key)) await SetEnabledAsync(key, true);
            }

            if (!target.Order.SequenceEqual(_saved.Order))
            {
                await api.UpdateFallbackAsync(new([.. target.Order.Select((key, i) => new AiFallbackEntryDto(key.Provider, key.Model, i))]));
                _saved = _saved with { Order = target.Order };
            }

            foreach (var (key, _) in ModelsOf(_saved))
            {
                if (target.IsOff(key) && !_saved.IsOff(key)) await SetEnabledAsync(key, false);
                if (target.Has(key) || !_saved.Has(key)) continue;
                foreach (var id in await FindIdsAsync(key)) await api.DeleteModelAsync(key.Provider, id);
                _saved = _saved.WithoutModel(key);
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            // Part of it may have been saved, or all of it when only the answer got lost. A new key cannot be checked.
            await ReloadAsync();
            return (!_mustReload && newApiKey is null && IsSame(_saved, target),
                ex is AiProviderRequestRejectedException ? ex.Message : null);
        }
    }

    // Ids and the position of a model do not count: the server decides them.
    private static bool IsSame(AiProvidersState saved, AiProvidersState target) =>
        saved.Order.SequenceEqual(target.Order)
        && saved.Providers.All(dto => target.Find(dto.ProviderName) is AiProviderDto wanted && wanted with { Models = dto.Models } == dto)
        && ModelsOf(saved).Select(stored => (stored.Key, stored.Model.IsEnabled)).ToHashSet()
            .SetEquals(ModelsOf(target).Select(wanted => (wanted.Key, wanted.Model.IsEnabled)));

    private async Task ReloadAsync()
    {
        _mustReload = true;
        try
        {
            if (await api.GetConfigurationAsync() is not AiConfigurationResponse configuration) return;
            _saved = new AiProvidersBoard(configuration).State;
            _mustReload = false;
        }
        catch (Exception)
        {
            // Still no connection. The next change tries again first.
        }
    }

    private static List<(AiModelKey Key, AiProviderModelDto Model)> ModelsOf(AiProvidersState state) =>
        [.. state.Providers.SelectMany(dto => dto.Models.Select(model => (new AiModelKey(dto.ProviderName, model.ModelName.Trim()), model)))];

    private async Task SetEnabledAsync(AiModelKey key, bool isEnabled)
    {
        foreach (var id in await FindIdsAsync(key)) await api.UpdateModelAsync(key.Provider, id, new(key.Model, isEnabled));
        _saved = _saved.WithEnabled(key, isEnabled);
    }

    // Adding a model does not return its id, and the API ignores a wrong one without an error.
    private async Task<IReadOnlyList<int>> FindIdsAsync(AiModelKey key)
    {
        var configuration = await api.GetConfigurationAsync();
        return [.. new AiProvidersState([], configuration!.Providers).Find(key.Provider)!.Models
            .Where(model => AiProvidersState.Is(model, key)).Select(model => model.Id)];
    }
}