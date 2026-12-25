using FinanceManager.Components.Features.Administration.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components.AiProviders;

public partial class AiProviderSettings : ComponentBase, IAsyncDisposable
{
    // The range the API accepts.
    private const int _minTimeout = 1;
    private const int _maxTimeout = 600;

    private ElementReference _element;
    private MudTextField<string>? _baseUrlField;
    private MudTextField<string>? _apiKeyField;
    private MudTextField<string>? _timeoutField;
    private IJSObjectReference? _module;

    // What was typed and differs from the saved value; null when it does not.
    private string? _baseUrl;
    private string? _timeout;
    private string _apiKey = string.Empty;
    private string? _baseUrlError;
    private string? _timeoutError;
    private bool _showsApiKey;
    private bool _isSaving;
    private bool _wasChanged;
    private bool _isDisposed;

    [Inject] public required IJSRuntime JS { get; set; }
    [Parameter, EditorRequired] public AiProviderEntry Provider { get; set; } = default!;
    /// <summary>Saves the settings and returns whether that worked. The second argument tries again with what is typed by then.</summary>
    [Parameter, EditorRequired] public Func<AiProviderSettingsInput, Func<Task>, Task<bool>> OnSave { get; set; } = default!;

    private bool IsChanged => _baseUrl is not null || _timeout is not null || _apiKey.Length > 0;
    private string SavedTimeout => Provider.RequestTimeoutSeconds.ToString();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/Administration/Components/AiProviders/AiProviderSettings.razor.js");
        }

        if (IsChanged == _wasChanged) return;
        _wasChanged = IsChanged;
        if (IsChanged && _module is not null)
            await _module.InvokeVoidAsync("reveal", _element);
    }

    private async Task SaveAsync()
    {
        if (_isSaving || !IsChanged) return;

        // GitHub Models keeps the address it has, because the API asks for one.
        var baseUrl = (_baseUrl ?? Provider.BaseUrl).Trim();
        var isUrlValid = Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        var isTimeoutValid = int.TryParse(_timeout ?? SavedTimeout, out var timeout) && timeout is >= _minTimeout and <= _maxTimeout;
        _baseUrlError = isUrlValid || !Provider.UsesBaseUrl ? null : "Enter a full address, such as https://host/v1.";
        _timeoutError = isTimeoutValid ? null : $"Enter {_minTimeout} to {_maxTimeout} seconds.";
        if ((_baseUrlError is not null ? _baseUrlField : _timeoutError is not null ? _timeoutField : null) is MudTextField<string> invalid)
        {
            await invalid.FocusAsync();
            return;
        }

        var changed = FirstChanged();
        _isSaving = true;
        StateHasChanged();
        try
        {
            var newApiKey = _apiKey.Trim();
            if (!await OnSave(new(baseUrl, newApiKey.Length > 0 ? newApiKey : null, timeout), SaveAgainAsync)) return;
        }
        finally
        {
            _isSaving = false;
        }

        Reset();
        if (changed is not null) await changed.FocusAsync();
    }

    private Task SaveAgainAsync() => _isDisposed ? Task.CompletedTask : InvokeAsync(async () =>
    {
        await SaveAsync();
        if (!_isDisposed) StateHasChanged();
    });

    private async Task CancelAsync()
    {
        if (_isSaving) return;
        var changed = FirstChanged();
        Reset();
        // The button is about to fold away with the focus on it.
        if (changed is not null) await changed.FocusAsync();
    }

    private Task OnKeyDownAsync(KeyboardEventArgs args) => args.Key == "Escape" ? CancelAsync() : Task.CompletedTask;

    private MudTextField<string>? FirstChanged() =>
        _baseUrl is not null ? _baseUrlField : _apiKey.Length > 0 ? _apiKeyField : _timeout is not null ? _timeoutField : null;

    private void Reset()
    {
        _baseUrl = _timeout = _baseUrlError = _timeoutError = null;
        _apiKey = string.Empty;
        _showsApiKey = false;
    }

    private string FieldId(string field) => $"fm-{field}-{Provider.Name}";

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        try
        {
            if (_module is not null) await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The browser is gone, and the module with it.
        }
    }
}