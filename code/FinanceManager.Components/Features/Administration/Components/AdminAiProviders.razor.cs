using FinanceManager.Components.Features.Administration.Components.AiProviders;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

/// <summary>
/// The answer order and the providers. This page connects the parts: it turns presses into changes, shows one message at
/// a time with Undo, and decides where the focus goes. <see cref="AiProvidersBoard"/> holds the rules and
/// <see cref="AiProvidersEditor"/> saves.
/// </summary>
public partial class AdminAiProviders : ComponentBase, IAsyncDisposable
{
    private const string _messageKey = "ai-providers";

    private ElementReference _root;
    private IJSObjectReference? _module;
    private bool _isLoading = true;
    private bool _isDisposed;
    private AiProvidersEditor? _editor;
    private RepeatedPress _repeatedPress = default!;
    private AiPress? _pressed;

    private readonly HashSet<string> _openProviders = [];
    private AiAddForm? _addForm;
    private AiNewModelForm? _newModelForm;
    private AiModelKey? _addedToOrder;
    private AiModelKey? _addedToProvider;

    private Snackbar? _message;
    private bool _isMessageFocused;
    private AiChange? _told;
    // After removing with the keyboard: where the focus goes from the message, without and with Undo.
    private (string? Leave, string? Undo) _focusAfterMessage;

    // Applied after the next render, when the page shows the change.
    private bool _slideAfterRender;
    private string? _movedModel;
    private (string Id, bool ScrollsIntoView)? _focusAfterRender;

    [Inject] public required AdminAiProvidersHttpClient ApiClient { get; set; }
    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Inject] public required TimeProvider Clock { get; set; }

    protected override async Task OnInitializedAsync()
    {
        _repeatedPress = new(Clock);
        try
        {
            if (await ApiClient.GetConfigurationAsync() is AiConfigurationResponse configuration)
                _editor = new(ApiClient, new(configuration));
        }
        catch (Exception)
        {
            // The page shows that nothing was loaded.
        }
        finally
        {
            _isLoading = false;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_editor is not null && _module is null)
        {
            var module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/Administration/Components/AdminAiProviders.razor.js");
            if (module is null) return;
            if (_isDisposed)
            {
                await module.DisposeAsync();
                return;
            }

            _module = module;
            await _module.InvokeVoidAsync("attach", _root);
        }

        if (_module is null) return;
        if (_slideAfterRender)
        {
            _slideAfterRender = false;
            await _module.InvokeVoidAsync("slide", _root, _movedModel);
        }

        if (_focusAfterRender is (string id, bool scrollsIntoView))
        {
            _focusAfterRender = null;
            await _module.InvokeVoidAsync("focus", _root, id, scrollsIntoView);
        }
    }

    private void NotePress(AiPress press) => _pressed = press;

    // Runs after the pressed button has noted what it is.
    private Task OnClickAsync(MouseEventArgs click)
    {
        var press = _repeatedPress.Resolve(_pressed, click);
        _pressed = null;
        return press is null ? Task.CompletedTask : ActAsync(press, byKeyboard: click.Detail == 0);
    }

    private Task OnUndoClickAsync(MouseEventArgs click)
    {
        // On a phone the message can appear under the finger, so a quick second tap is not an Undo.
        var press = _repeatedPress.Resolve(new(AiPressKind.Undo), click);
        return press is null ? Task.CompletedTask : ActAsync(press, byKeyboard: click.Detail == 0);
    }

    private Task ActAsync(AiPress press, bool byKeyboard) => press switch
    {
        { Kind: AiPressKind.MoveUp, Key: AiModelKey key } => MoveAsync(key, -1),
        { Kind: AiPressKind.MoveDown, Key: AiModelKey key } => MoveAsync(key, 1),
        { Kind: AiPressKind.RemoveFromOrder, Key: AiModelKey key } => RemoveFromOrderAsync(key, byKeyboard),
        { Kind: AiPressKind.RemoveFromProvider, Key: AiModelKey key } => RemoveFromProviderAsync(key, byKeyboard),
        { Kind: AiPressKind.TurnModelOn, Key: AiModelKey key } => ApplyAsync(() => _editor!.TurnModelOn(key), focus: $"up:{key.Id}"),
        { Kind: AiPressKind.AddToOrder, Key: AiModelKey key } => ApplyAsync(() => _editor!.AddToOrder(key), focus: $"model:{key.Id}", addedToOrder: key),
        { Kind: AiPressKind.OpenAddForm } => OpenAddFormAsync(),
        { Kind: AiPressKind.OpenNewModelForm, Provider: string provider } => OpenNewModelFormAsync(provider),
        { Kind: AiPressKind.OpenApiKey, Provider: string provider } => OpenApiKeyAsync(provider),
        { Kind: AiPressKind.ToggleProvider, Provider: string provider } => ToggleProviderAsync(provider),
        { Kind: AiPressKind.Undo } => UndoAsync(byKeyboard),
        _ => Task.CompletedTask,
    };

    private Task MoveAsync(AiModelKey key, int step)
    {
        var button = $"{(step < 0 ? "up" : "down")}:{key.Id}";
        // A repeated click can land on another button; the focus belongs to the one that is acting, also at the ends.
        return ApplyAsync(() =>
        {
            // Read only now: another quick click may have moved the model since this one.
            var place = _editor!.Board.PlaceOf(key) + step;
            return place < 0 ? null : _editor.Move(key, place);
        }, focus: button, moved: key);
    }

    // A dropped row, or an arrow key on its handle. The script has already slid the rows.
    private async Task PlaceAsync((AiModelKey Key, int Place) target)
    {
        _repeatedPress.Reset();
        var change = _editor!.Move(target.Key, target.Place);
        StateHasChanged();
        // Not awaited: the script waits for this call before it shows the row in its new place.
        if (change is not null) _ = SaveAndTellAsync(change);
        await Task.CompletedTask;
    }

    private Task RemoveFromOrderAsync(AiModelKey key, bool byKeyboard)
    {
        var place = _editor!.Board.PlaceOf(key);
        return ApplyAsync(() => _editor.RemoveFromOrder(key), focusesUndo: byKeyboard, focusAfterMessage: () =>
        {
            var order = _editor.Board.Order;
            return ($"remove:{order[Math.Min(place, order.Count - 1)].Id}", $"remove:{key.Id}");
        });
    }

    private Task RemoveFromProviderAsync(AiModelKey key, bool byKeyboard)
    {
        var board = _editor!.Board;
        if (board.ProviderOf(key) is not AiProviderEntry provider) return Task.CompletedTask;
        var position = board.ModelsOf(provider).ToList().IndexOf(key);
        return ApplyAsync(() => _editor.RemoveFromProvider(key), focusesUndo: byKeyboard, focusAfterMessage: () =>
        {
            var left = board.ModelsOf(provider);
            if (left.Count == 0) return ($"new:{provider.Name}", $"delete:{key.Id}");
            var next = left[Math.Min(position, left.Count - 1)];
            // The only model in the order has no button.
            return ($"{(board.IsOnlyModelInOrder(next) ? "model" : "delete")}:{next.Id}", $"delete:{key.Id}");
        });
    }

    private async Task OpenAddFormAsync()
    {
        await RememberAsync();
        _addForm = new();
        _addForm.Choose(_editor!.Board.SuggestProvider(), _editor.Board);
        ClearHighlight();
        ShowAfterRender("add-provider", scrollsIntoView: true);
    }

    private async Task CancelAddForm()
    {
        await RememberAsync();
        _addForm = null;
        ShowAfterRender("add");
    }

    private async Task SubmitAddFormAsync()
    {
        if (_addForm is not AiAddForm form) return;
        form.Problem = null;
        if (form.Model is not AiModelKey key)
        {
            form.Error = "Choose a model.";
            ShowAfterRender("add-model");
            return;
        }

        form.IsSaving = true;
        var change = _editor!.AddToOrder(key, showsAtOnce: false);
        form.Problem = await change.Saved;
        form.IsSaving = false;
        if (form.Problem is not null)
        {
            ShowAfterRender("add-submit", scrollsIntoView: true);
            return;
        }

        await RememberAsync();
        _addForm = null;
        // The board already has the row, but nothing has been drawn since the page was measured.
        ShowAfterRender($"up:{key.Id}", scrollsIntoView: true);
        await SaveAndTellAsync(change, addedToOrder: key);
    }

    private async Task OpenNewModelFormAsync(string providerName)
    {
        if (_editor!.Board.FindProvider(providerName) is not AiProviderEntry provider) return;
        await RememberAsync();
        _newModelForm = new(provider);
        _openProviders.Add(provider.Name);
        ClearHighlight();
        ShowAfterRender($"new-name:{provider.Name}", scrollsIntoView: true);
    }

    private async Task CancelNewModel()
    {
        if (_newModelForm is not AiNewModelForm form) return;
        await RememberAsync();
        _newModelForm = null;
        ShowAfterRender($"new:{form.Provider.Name}");
    }

    private async Task SubmitNewModelAsync()
    {
        if (_newModelForm is not AiNewModelForm form) return;
        var nameField = $"new-name:{form.Provider.Name}";
        form.HasFailed = false;
        if (form.Validate(_editor!.Board) is not AiModelKey key)
        {
            ShowAfterRender(nameField);
            return;
        }

        form.IsSaving = true;
        var change = _editor.AddModel(key);
        var problem = await change.Saved;
        form.IsSaving = false;
        if (problem is not null)
        {
            form.HasFailed = true;
            ShowAfterRender(nameField, scrollsIntoView: true);
            return;
        }

        await RememberAsync();
        if (_addForm is { Model: null } addForm && addForm.Provider == form.Provider) addForm.Choose(key);
        // The form of another provider can have been opened meanwhile.
        if (_newModelForm == form)
        {
            _newModelForm = null;
            ShowAfterRender($"to-order:{key.Id}", scrollsIntoView: true);
        }

        await SaveAndTellAsync(change, addedToProvider: key);
    }

    private async Task OpenApiKeyAsync(string providerName)
    {
        await RememberAsync();
        _openProviders.Add(providerName);
        ShowAfterRender($"key:{providerName}", scrollsIntoView: true);
    }

    private async Task ToggleProviderAsync(string providerName)
    {
        await RememberAsync();
        if (!_openProviders.Remove(providerName)) _openProviders.Add(providerName);
        StateHasChanged();
    }

    private async Task<bool> SaveSettingsAsync(AiProviderEntry provider, AiProviderSettingsInput input)
    {
        var change = _editor!.SaveSettings(provider, input);
        var problem = await change.Saved;
        if (_isDisposed) return false;
        if (problem is not null)
        {
            ShowError(problem);
            return false;
        }

        // The note "No key saved" may leave the rows above.
        StateHasChanged();
        await SaveAndTellAsync(change);
        return true;
    }

    private async Task UndoAsync(bool byKeyboard)
    {
        var undo = _told?.Undo;
        var focus = _focusAfterMessage.Undo;
        CloseMessage();
        if (undo is not null)
            await ApplyAsync(undo, focus: byKeyboard ? focus : null, scrollsIntoView: true);
    }

    /// <summary>Shows a change on the page while it is being saved.</summary>
    private async Task ApplyAsync(Func<AiChange?> apply, string? focus = null, bool scrollsIntoView = false, bool focusesUndo = false,
        Func<(string Leave, string Undo)>? focusAfterMessage = null, AiModelKey? moved = null, AiModelKey? addedToOrder = null)
    {
        await RememberAsync();
        var change = apply();
        _movedModel = moved?.Id;
        if (focus is not null) ShowAfterRender(focus, scrollsIntoView);
        else StateHasChanged();
        if (change is not null)
            await SaveAndTellAsync(change, addedToOrder, focusAfterMessage: focusesUndo ? focusAfterMessage?.Invoke() : null);
    }

    private async Task SaveAndTellAsync(AiChange change, AiModelKey? addedToOrder = null, AiModelKey? addedToProvider = null,
        (string Leave, string Undo)? focusAfterMessage = null)
    {
        // The save goes on after the user left the page, but there is nothing left to show it on.
        if (_isDisposed) return;
        if (change.Message is not null) ShowMessage(change, focusAfterMessage);
        (_addedToOrder, _addedToProvider) = (addedToOrder, addedToProvider);
        StateHasChanged();

        if (await change.Saved is not string problem || _isDisposed) return;

        await RememberAsync();
        // A newer change keeps its message, because Undo is on it.
        if (_told is null || ReferenceEquals(_told, change)) ShowError(problem);
        else Snackbar.Add(problem, Severity.Error, Configure);
        StateHasChanged();
    }

    private void ShowMessage(AiChange change, (string Leave, string Undo)? focusAfterMessage)
    {
        var replaces = _message is not null;
        CloseMessage();
        _told = change;
        if (focusAfterMessage is (string leave, string back)) _focusAfterMessage = (leave, back);
        var parameters = new Dictionary<string, object>
        {
            [nameof(AiProviderMessage.Text)] = change.Message!,
            [nameof(AiProviderMessage.TakesFocus)] = focusAfterMessage is not null,
            [nameof(AiProviderMessage.OnUndo)] = change.Undo is null ? default : EventCallback.Factory.Create<MouseEventArgs>(this, OnUndoClickAsync),
            [nameof(AiProviderMessage.OnLeave)] = EventCallback.Factory.Create(this, LeaveMessage),
            [nameof(AiProviderMessage.OnClose)] = EventCallback.Factory.Create(this, LeaveAndCloseMessage),
            [nameof(AiProviderMessage.OnFocusChanged)] = EventCallback.Factory.Create<bool>(this, OnMessageFocusChanged),
        };
        _message = Snackbar.Add<AiProviderMessage>(parameters, Severity.Normal, options =>
        {
            Configure(options);
            options.HideIcon = true;
            options.ShowCloseIcon = false;
            // The next message only changes the text, so it does not fade in again.
            options.ShowTransitionDuration = replaces ? 0 : 220;
        }, _messageKey);
        if (_message is not null) _message.OnClose += OnMessageTimedOut;
    }

    private void ShowError(string text)
    {
        // The row that was removed is back, so the focus returns to it.
        if (_isMessageFocused) _focusAfterRender = (_focusAfterMessage.Undo ?? "add", false);
        CloseMessage();
        _message = Snackbar.Add(text, Severity.Error, Configure, _messageKey);
        if (_message is not null) _message.OnClose += OnMessageTimedOut;
    }

    private static void Configure(SnackbarOptions options)
    {
        options.VisibleStateDuration = 7000;
        options.HideTransitionDuration = 220;
        options.CloseAfterNavigation = true;
    }

    // The highlight of a new model leaves with its message.
    private void CloseMessage()
    {
        if (_message is not null) Snackbar.Remove(_message);
        _message = null;
        _told = null;
        _isMessageFocused = false;
        _focusAfterMessage = default;
        ClearHighlight();
    }

    private void OnMessageTimedOut(Snackbar message) => InvokeAsync(() =>
    {
        if (_message != message) return;
        CloseMessage();
        StateHasChanged();
    });

    private void OnMessageFocusChanged(bool isFocused)
    {
        _isMessageFocused = isFocused;
        // MudBlazor pauses a message under the pointer, but not one with the focus.
        _message?.PauseTransitions(isFocused);
    }

    private void LeaveMessage()
    {
        if (_focusAfterMessage.Leave is string id) ShowAfterRender(id, scrollsIntoView: true);
    }

    private void LeaveAndCloseMessage()
    {
        LeaveMessage();
        CloseMessage();
    }

    private void ClearHighlight() => (_addedToOrder, _addedToProvider) = (null, null);

    private void ShowAfterRender(string focus, bool scrollsIntoView = false)
    {
        _focusAfterRender = (focus, scrollsIntoView);
        StateHasChanged();
    }

    // Notes where everything is, so it can slide from there once the change is drawn.
    private async Task RememberAsync()
    {
        if (_module is null || _isDisposed) return;
        await _module.InvokeVoidAsync("remember", _root);
        _slideAfterRender = true;
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        // Undo belongs to this page.
        if (_message is not null) Snackbar.Remove(_message);
        try
        {
            if (_module is not null)
            {
                await _module.InvokeVoidAsync("detach", _root);
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The browser is gone, and its listeners with it.
        }
    }
}