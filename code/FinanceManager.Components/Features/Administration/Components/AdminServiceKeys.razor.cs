using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminServiceKeys : IAsyncDisposable
{
    private sealed class ServiceModel(ExternalServiceDto dto)
    {
        public string ServiceName => dto.ServiceName;
        public string DisplayName => dto.DisplayName;
        public string DocsUrl => dto.DocsUrl;
        public string Purpose => ServiceName switch
        {
            "AlphaVantage" => "Stock prices",
            "Eodhd" => "Backup prices",
            "OpenFigi" => "Ticker and ISIN lookup",
            _ => dto.Description
        };

        public string BaseUrl { get; set; } = dto.BaseUrl;
        public bool IsEnabled { get; set; } = dto.IsEnabled;
        public string? NewApiKey { get; set; }
        public bool HasApiKey { get; private set; } = dto.HasApiKey;
        public bool SavedEnabled { get; private set; } = dto.IsEnabled;
        private string _savedAddress = dto.BaseUrl;

        public bool IsDirty => BaseUrl != _savedAddress || IsEnabled != SavedEnabled || !string.IsNullOrWhiteSpace(NewApiKey);

        public void MarkSaved(string address, bool replacedKey)
        {
            _savedAddress = address;
            SavedEnabled = IsEnabled;
            HasApiKey |= replacedKey;
            Reset();
        }

        public void Reset()
        {
            BaseUrl = _savedAddress;
            IsEnabled = SavedEnabled;
            NewApiKey = null;
        }
    }

    [Inject] public AdminServiceKeysHttpClient ApiClient { get; set; } = default!;
    [Inject] public AdminMaintenanceKeyHttpClient MaintenanceKeyClient { get; set; } = default!;
    [Inject] public StatusMessages Messages { get; set; } = default!;
    [Inject] public IDialogService Dialogs { get; set; } = default!;
    [Inject] public IJSRuntime JS { get; set; } = default!;

    private ElementReference _root;
    private IJSObjectReference? _script;
    private bool _initialSelectionPending;
    private bool _focusHeading;
    private string? _returnFocus;
    private IReadOnlyList<ServiceModel> _services = [];
    private ServiceModel? _selected;
    private bool _maintenanceOpen;
    private bool PanelOpen => _selected is not null || _maintenanceOpen;
    private bool _showApiKey;
    private bool _invalidAddress;
    private bool _isLoading = true;
    private bool _hasLoadError;
    private bool _busy;
    private bool _disposed;
    private MaintenanceKeyStatusResponse? _maintenanceKeyStatus;
    private string? _generatedMaintenanceKey;
    private bool HasMaintenanceKey => _maintenanceKeyStatus?.HasKey == true;
    private string MaintenanceKeySummary => _maintenanceKeyStatus?.CreatedAt is DateTimeOffset created
        ? $"Created {created.UtcDateTime:dd MMM yyyy, HH:mm} UTC"
        : HasMaintenanceKey ? "Saved" : "None";

    protected override Task OnInitializedAsync() => LoadAsync();

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            var script = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/Administration/Components/AdminServiceKeys.razor.js");
            if (_disposed)
            {
                await script.DisposeAsync();
                return;
            }

            _script = script;
        }

        if (_script is null || _disposed) return;

        if (_initialSelectionPending)
        {
            _initialSelectionPending = false;
            if (_services.FirstOrDefault() is ServiceModel first && !PanelOpen
                && await _script.InvokeAsync<bool>("isWide") && !_disposed && !PanelOpen)
            {
                _selected = first;
                StateHasChanged();
            }
        }

        if (_focusHeading || _returnFocus is not null)
        {
            var target = _returnFocus;
            _focusHeading = false;
            _returnFocus = null;
            await _script.InvokeVoidAsync("focus", _root, target);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        ResetDraft();
        ForgetGeneratedKey();
        if (_script is not null) await _script.DisposeAsync();
    }

    private async Task LoadAsync()
    {
        _isLoading = true;
        _hasLoadError = false;
        try
        {
            var configuration = await ApiClient.GetConfigurationAsync();
            var maintenance = await MaintenanceKeyClient.GetStatusAsync();
            if (configuration is null || maintenance is null)
            {
                _hasLoadError = true;
                return;
            }

            _services = configuration.Services.Select(dto => new ServiceModel(dto)).ToArray();
            _maintenanceKeyStatus = maintenance;
            _initialSelectionPending = true;
        }
        catch (Exception)
        {
            _hasLoadError = true;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task SelectAsync(ServiceModel? service)
    {
        if (_selected == service && PanelOpen) return;
        if (!await CanLeaveAsync()) return;

        ResetDraft();
        ForgetGeneratedKey();
        _selected = service;
        _maintenanceOpen = service is null;
        _focusHeading = true;
    }

    private async Task CloseAsync()
    {
        if (!PanelOpen || !await CanLeaveAsync()) return;

        _returnFocus = _selected?.ServiceName ?? "maintenance";
        ResetDraft();
        ForgetGeneratedKey();
        _selected = null;
        _maintenanceOpen = false;
    }

    private Task HandleKeyAsync(KeyboardEventArgs args) =>
        args.Key == "Escape" ? CloseAsync() : Task.CompletedTask;

    private async Task OnLeavingAsync(LocationChangingContext context)
    {
        if (!await CanLeaveAsync()) context.PreventNavigation();
    }

    private async Task<bool> CanLeaveAsync() =>
        !_busy && (_selected?.IsDirty != true ||
            await Dialogs.ShowMessageBoxAsync("Discard changes?", "Your edits will be lost.",
                yesText: "Discard", cancelText: "Keep editing") == true);

    private void ResetDraft()
    {
        _selected?.Reset();
        _showApiKey = false;
        _invalidAddress = false;
    }

    private void ToggleApiKeyVisibility() => _showApiKey = !_showApiKey;

    private static bool IsValidAddress(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host);

    private async Task SaveServiceAsync(ServiceModel service)
    {
        if (_busy || !service.IsDirty) return;

        _invalidAddress = !IsValidAddress(service.BaseUrl);
        if (_invalidAddress) return;

        _busy = true;
        try
        {
            var address = service.BaseUrl.Trim();
            var replacement = string.IsNullOrWhiteSpace(service.NewApiKey) ? null : service.NewApiKey.Trim();
            await ApiClient.UpdateServiceAsync(service.ServiceName, new UpdateServiceKeyRequest(address, replacement, service.IsEnabled));

            service.MarkSaved(address, replacement is not null);
            _showApiKey = false;
            if (!_disposed) Messages.Show($"{service.DisplayName} saved.");
        }
        catch (Exception)
        {
            if (!_disposed) Messages.ShowError($"Unable to save {service.DisplayName}. Please try again.");
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task GenerateMaintenanceKeyAsync()
    {
        if (_busy) return;

        _busy = true;
        try
        {
            if (HasMaintenanceKey &&
                await Dialogs.ShowMessageBoxAsync("Replace the maintenance key?",
                    "Scheduled jobs need the new key as soon as the old one stops working.",
                    yesText: "Replace", cancelText: "Cancel") != true) return;

            var generated = await MaintenanceKeyClient.GenerateAsync();
            if (_disposed) return;
            if (generated is null)
            {
                Messages.ShowError("Failed to generate the maintenance key.");
                return;
            }

            _generatedMaintenanceKey = generated.Key;
            _maintenanceKeyStatus = new MaintenanceKeyStatusResponse(true, generated.CreatedAt);
            Messages.Show("Maintenance key generated.");
        }
        catch (Exception)
        {
            if (!_disposed) Messages.ShowError("Failed to generate the maintenance key.");
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task RevokeMaintenanceKeyAsync()
    {
        if (_busy || !HasMaintenanceKey) return;

        _busy = true;
        try
        {
            if (await Dialogs.ShowMessageBoxAsync("Revoke the maintenance key?",
                "Scheduled jobs stop until you create a new key.",
                yesText: "Revoke", cancelText: "Cancel") != true) return;

            var revoked = await MaintenanceKeyClient.RevokeAsync();
            if (_disposed) return;
            ForgetGeneratedKey();
            _maintenanceKeyStatus = new MaintenanceKeyStatusResponse(false, null);
            Messages.Show(revoked ? "Maintenance key revoked." : "There was no maintenance key to revoke.");
        }
        catch (Exception)
        {
            if (!_disposed) Messages.ShowError("Failed to revoke the maintenance key.");
        }
        finally
        {
            _busy = false;
        }
    }

    private void ForgetGeneratedKey() => _generatedMaintenanceKey = null;

    private async Task CopyMaintenanceKeyAsync()
    {
        if (_generatedMaintenanceKey is null) return;

        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", _generatedMaintenanceKey);
            if (!_disposed) Messages.Show("Maintenance key copied.");
        }
        catch (JSException)
        {
            if (!_disposed) Messages.ShowError("Could not copy the maintenance key. Select and copy the displayed value.");
        }
    }
}