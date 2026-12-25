using FinanceManager.Components.Features.Administration.Components.AiProviders;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.Administration.Components;

/// <summary>
/// The answer order and the providers. This page connects the parts: it turns presses into changes, shows one message at
/// a time with Undo, and decides where the focus goes. <see cref="AiProvidersBoard"/> holds the rules and
/// <see cref="AiProvidersEditor"/> saves.
/// </summary>
public partial class AdminAiProviders : ComponentBase, IAsyncDisposable
{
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

    private StatusMessage? _feedback;
    // Each belongs to its form: once that is closed or sent again, it is no news any more.
    private StatusMessage? _addFormProblem;
    private StatusMessage? _newModelProblem;

    // Applied after the next render, when the page shows the change.
    private bool _slideAfterRender;
    private string? _movedModel;
    private (string Id, bool ScrollsIntoView)? _focusAfterRender;

    [Inject] public required AdminAiProvidersHttpClient ApiClient { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Inject] public required TimeProvider Clock { get; set; }

    protected override Task OnInitializedAsync()
    {
        _repeatedPress = new(Clock);
        Messages.Changed += OnMessagesChanged;
        return LoadAsync();
    }

    private async Task LoadAsync()
    {
        _isLoading = true;
        try
        {
            if (await ApiClient.GetConfigurationAsync() is AiConfigurationResponse configuration)
                _editor = new(ApiClient, new(configuration));
        }
        catch (Exception)
        {
            // The page offers to load them again where they would be.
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
        return ApplyAsync(() => _editor.RemoveFromOrder(key), focusAfterRemoval: byKeyboard ? () =>
        {
            var order = _editor.Board.Order;
            return ($"remove:{order[Math.Min(place, order.Count - 1)].Id}", $"remove:{key.Id}");
        }
        : null);
    }

    private Task RemoveFromProviderAsync(AiModelKey key, bool byKeyboard)
    {
        var board = _editor!.Board;
        if (board.ProviderOf(key) is not AiProviderEntry provider) return Task.CompletedTask;
        var position = board.ModelsOf(provider).ToList().IndexOf(key);
        return ApplyAsync(() => _editor.RemoveFromProvider(key), focusAfterRemoval: byKeyboard ? () =>
        {
            var left = board.ModelsOf(provider);
            if (left.Count == 0) return ($"new:{provider.Name}", $"delete:{key.Id}");
            var next = left[Math.Min(position, left.Count - 1)];
            // The only model in the order has no button.
            return ($"{(board.IsOnlyModelInOrder(next) ? "model" : "delete")}:{next.Id}", $"delete:{key.Id}");
        }
        : null);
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
        Forget(ref _addFormProblem);
        ShowAfterRender("add");
    }

    private async Task SubmitAddFormAsync()
    {
        if (_addForm is not AiAddForm form) return;
        if (form.Model is not AiModelKey key)
        {
            form.Error = "Choose a model.";
            ShowAfterRender("add-model");
            return;
        }

        Forget(ref _addFormProblem);
        form.IsSaving = true;
        var change = _editor!.AddToOrder(key, showsAtOnce: false);
        var problem = await change.Saved;
        if (_isDisposed) return;
        form.IsSaving = false;
        if (problem is not null && _addForm != form)
        {
            Messages.ShowError(problem);
            return;
        }

        if (problem is not null)
        {
            _addFormProblem = Messages.ShowError(problem, () => OnPageAsync(() => _addForm == form ? SubmitAddFormAsync() : Task.CompletedTask));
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
        Forget(ref _newModelProblem);
        _openProviders.Add(provider.Name);
        ClearHighlight();
        ShowAfterRender($"new-name:{provider.Name}", scrollsIntoView: true);
    }

    private async Task CancelNewModel()
    {
        if (_newModelForm is not AiNewModelForm form) return;
        await RememberAsync();
        _newModelForm = null;
        Forget(ref _newModelProblem);
        ShowAfterRender($"new:{form.Provider.Name}");
    }

    private async Task SubmitNewModelAsync()
    {
        if (_newModelForm is not AiNewModelForm form) return;
        var nameField = $"new-name:{form.Provider.Name}";
        if (form.Validate(_editor!.Board) is not AiModelKey key)
        {
            ShowAfterRender(nameField);
            return;
        }

        Forget(ref _newModelProblem);
        form.IsSaving = true;
        var change = _editor.AddModel(key);
        var problem = await change.Saved;
        if (_isDisposed) return;
        form.IsSaving = false;
        if (problem is not null && _newModelForm != form)
        {
            // The form is gone, so there is nothing to try again.
            Messages.ShowError(problem);
            return;
        }

        if (problem is not null)
        {
            _newModelProblem = Messages.ShowError(problem, () => OnPageAsync(() => _newModelForm == form ? SubmitNewModelAsync() : Task.CompletedTask));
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

    private void Forget(ref StatusMessage? problem)
    {
        if (problem is not StatusMessage told) return;
        problem = null;
        Messages.Close(told);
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

    private async Task<bool> SaveSettingsAsync(AiProviderEntry provider, AiProviderSettingsInput input, Func<Task> tryAgain)
    {
        var about = ("ai-provider-settings", provider.Name);
        var change = _editor!.SaveSettings(provider, input);
        var problem = await change.Saved;
        if (_isDisposed) return false;
        if (problem is not null)
        {
            Messages.ShowError(problem, () => OnPageAsync(tryAgain), about);
            return false;
        }

        // The note "No key saved" may leave the rows above.
        StateHasChanged();
        await SaveAndTellAsync(change);
        Messages.Settle(about);
        return true;
    }

    /// <summary>Shows a change on the page while it is being saved.</summary>
    private async Task ApplyAsync(Func<AiChange?> apply, string? focus = null, bool scrollsIntoView = false,
        Func<(string Leave, string Undo)>? focusAfterRemoval = null, AiModelKey? moved = null, AiModelKey? addedToOrder = null)
    {
        await RememberAsync();
        if (_isDisposed) return;
        var change = apply();
        var removalFocus = change is null ? null : focusAfterRemoval?.Invoke();
        _movedModel = moved?.Id;
        if ((focus ?? removalFocus?.Leave) is string next) ShowAfterRender(next, scrollsIntoView || removalFocus is not null);
        else StateHasChanged();
        if (change is not null) await SaveAndTellAsync(change, addedToOrder, undoFocus: removalFocus?.Undo);
    }

    private async Task SaveAndTellAsync(AiChange change, AiModelKey? addedToOrder = null, AiModelKey? addedToProvider = null,
        string? undoFocus = null)
    {
        if (_isDisposed) return;
        StatusMessage? feedback = null;
        if (change.Message is string text)
        {
            Func<Task>? undo = change.Undo is null ? null : () => OnPageAsync(() => ApplyAsync(change.Undo, undoFocus, scrollsIntoView: true));
            feedback = Messages.Show(text, undo);
        }

        _feedback = feedback;
        (_addedToOrder, _addedToProvider) = (addedToOrder, addedToProvider);
        StateHasChanged();

        var problem = await change.Saved;
        if (_isDisposed) return;
        if (problem is not null)
        {
            await RememberAsync();
            if (_isDisposed) return;
            if (feedback is not null) Messages.Close(feedback);
            Messages.ShowError(problem, change.Retry is null ? null : () => OnPageAsync(() => ApplyAsync(change.Retry)));
        }
        StateHasChanged();
    }

    private Task OnPageAsync(Func<Task> action) => InvokeAsync(async () =>
    {
        if (_isDisposed) return;
        await action();
        if (!_isDisposed) StateHasChanged();
    });

    private void OnMessagesChanged()
    {
        if (_isDisposed || _feedback is null || ReferenceEquals(_feedback, Messages.Current)) return;
        _feedback = null;
        ClearHighlight();
        _ = InvokeAsync(StateHasChanged);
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
        Messages.Changed -= OnMessagesChanged;
        if (_feedback is not null && _feedback.EndsWithPage) Messages.Close(_feedback);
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