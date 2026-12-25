using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Identity.Validation;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Components.Features.Identity.Components;

public partial class UserSettingsPage : IDisposable
{
    private const string _requiredDeleteConfirmation = "delete my account";
    private readonly DialogOptions _deleteDialogOptions = new() { BackdropClick = false, CloseOnEscapeKey = true };

    private enum Editor { None, Benchmark, Password, GiftCode }

    private UserSession? _loggedUser;
    private Domain.Identity.Entities.User? _userData;
    private RecordCapacity? _recordCapacity;
    private List<Currency> _currencies = [];
    private int _currencyId;
    private InstrumentSearchResultDto? _benchmark;
    private long? _benchmarkId;
    private string? _mcpAddress;
    private bool _isLoadingPage;
    private bool _benchmarkLoaded;
    private bool _mcpEnabled = true;
    private bool _isDisposed;
    private bool _savingPreference;
    private bool _showDeleteConfirmation;
    private bool _isDeletingAccount;
    private bool _isSavingPassword;
    private bool _isRedeemingGiftCode;
    private string? _deleteConfirmation;
    private string? _currentPassword;
    private string? _newPassword;
    private string? _confirmPassword;
    private string _giftCode = string.Empty;
    private Editor _editor;
    private Editor _restoreFocus;
    private bool _focusField;
    private bool _focusCurrency;
    private ElementReference _currencySelect;
    private ElementReference _firstField;
    private ElementReference _benchmarkButton;
    private ElementReference _passwordButton;
    private ElementReference _giftButton;
    private MudAutocomplete<InstrumentSearchResultDto>? _benchmarkSearch;
    private StatusMessage? _editorError;
    private StatusMessage? _preferenceMessage;

    [Inject] public required IUserService UserService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required CurrencyHttpClient CurrencyHttpClient { get; set; }
    [Inject] public required InstrumentSearchHttpClient InstrumentSearchHttpClient { get; set; }
    [Inject] public required UserSettingsService UserSettingsService { get; set; }
    [Inject] public required GiftCodeHttpClient GiftCodeHttpClient { get; set; }
    [Inject] public required NavigationManager NavigationManager { get; set; }
    [Inject] public required HttpClient Http { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required ILogger<UserSettingsPage> Logger { get; set; }

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        _isLoadingPage = true;
        try
        {
            _loggedUser = await LoginService.GetLoggedUser();
            _userData = _loggedUser is null ? null : await UserService.GetUser(_loggedUser.UserId);
            if (_userData is null)
            {
                if (!_isDisposed) Messages.ShowError("Settings could not be loaded.", () => InvokeAsync(ReloadAsync));
                return;
            }

            _currencyId = _userData.PreferredCurrencyId;
            _benchmarkLoaded = false;
            StateHasChanged();
            await Task.WhenAll(
                LoadPartAsync("currencies", LoadCurrenciesAsync),
                LoadPartAsync("the benchmark", LoadBenchmarkAsync),
                LoadPartAsync("storage usage", LoadCapacityAsync),
                LoadPartAsync("the address for AI apps", LoadMcpAddressAsync));
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load user settings");
            if (!_isDisposed) Messages.ShowError("Settings could not be loaded.", () => InvokeAsync(ReloadAsync));
        }
        finally
        {
            _isLoadingPage = false;
        }
    }

    private async Task LoadPartAsync(string name, Func<Task> load)
    {
        try
        {
            await load();
            if (!_isDisposed) StateHasChanged();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load {Setting}", name);
            if (!_isDisposed)
                Messages.ShowError($"Could not load {name}.", () => InvokeAsync(() => LoadPartAsync(name, load)));
        }
    }

    private async Task LoadCurrenciesAsync()
    {
        _currencies = await CurrencyHttpClient.GetAll();
        if (!_currencies.Any(currency => currency.Id == _currencyId))
            _currencyId = DefaultCurrency.PLN.Id;
    }

    private async Task LoadBenchmarkAsync()
    {
        _benchmarkId = _userData!.PreferredBenchmarkListingId;
        _benchmark = _benchmarkId is long listingId
            ? await InstrumentSearchHttpClient.GetListingAsync(listingId, throwOnFailure: true)
            : null;
        _benchmarkLoaded = true;
        UserSettingsService.SetBenchmark(_benchmark);
    }

    private async Task LoadCapacityAsync()
    {
        _recordCapacity = await UserService.GetRecordCapacity(_userData!.UserId)
            ?? throw new InvalidOperationException("No record capacity was returned.");
    }

    private async Task LoadMcpAddressAsync()
    {
        using var response = await Http.GetAsync("/.well-known/mcp.json");
        _mcpEnabled = response.StatusCode != HttpStatusCode.NotFound;
        if (!_mcpEnabled) return;
        response.EnsureSuccessStatusCode();
        var discovery = await response.Content.ReadFromJsonAsync<JsonElement>();
        _mcpAddress = discovery.GetProperty("mcp_endpoint").GetString();
        if (string.IsNullOrWhiteSpace(_mcpAddress))
            throw new InvalidOperationException("No address was returned.");
    }

    public void Dispose() => _isDisposed = true;

    private async Task ReloadAsync()
    {
        await LoadAsync();
        StateHasChanged();
    }

    private async Task ReloadAfterRedemptionAsync()
    {
        CloseEditor();
        await LoadPartAsync("your updated plan", RefreshPlanAsync);
    }

    private async Task RefreshPlanAsync()
    {
        var refreshedUser = await UserService.GetUser(_loggedUser!.UserId)
            ?? throw new InvalidOperationException("No user was returned.");
        _userData = refreshedUser;
        UserService.NotifyUserChanged(refreshedUser);
        await LoadCapacityAsync();
    }

    private async Task CopyAddressAsync()
    {
        if (_mcpAddress is null) return;
        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", _mcpAddress);
            Messages.Show("Address copied.");
        }
        catch (JSException)
        {
            if (!_isDisposed) Messages.ShowError("Could not copy the address.", CopyAddressAsync);
        }
    }

    private bool PasswordMismatch => !string.IsNullOrEmpty(_confirmPassword) && _newPassword != _confirmPassword;

    private bool CanChangePassword => !string.IsNullOrEmpty(_currentPassword) &&
        _newPassword is string password && password == _confirmPassword && NewPasswordRule.IsMet(password);

    private void OpenEditor(Editor editor)
    {
        if (_isSavingPassword || _isRedeemingGiftCode || _savingPreference) return;
        CloseEditor();
        _restoreFocus = Editor.None;
        _editor = editor;
        _focusField = editor is Editor.Password or Editor.GiftCode;
    }

    private void CloseEditor()
    {
        if (_isSavingPassword || _isRedeemingGiftCode) return;
        _restoreFocus = _editor;
        _editor = Editor.None;
        _focusField = false;
        _currentPassword = _newPassword = _confirmPassword = null;
        _giftCode = string.Empty;
        if (_editorError is not null)
        {
            Messages.Close(_editorError);
            _editorError = null;
        }
    }

    private void HandleEditorKey(KeyboardEventArgs args)
    {
        if (args.Key == "Escape") CloseEditor();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusField)
        {
            _focusField = false;
            await _firstField.FocusAsync(preventScroll: true);
        }
        else if (_focusCurrency && !_savingPreference)
        {
            _focusCurrency = false;
            await _currencySelect.FocusAsync(preventScroll: true);
        }
        else if (_restoreFocus != Editor.None && !_savingPreference)
        {
            var button = _restoreFocus switch
            {
                Editor.Benchmark => _benchmarkButton,
                Editor.Password => _passwordButton,
                _ => _giftButton
            };
            _restoreFocus = Editor.None;
            await button.FocusAsync(preventScroll: true);
        }
    }

    private async Task SavePasswordAsync()
    {
        if (_loggedUser is null || _isSavingPassword || !CanChangePassword) return;

        if (_editorError is not null) Messages.Close(_editorError);
        _isSavingPassword = true;
        try
        {
            if (await UserService.UpdatePassword(_loggedUser.UserId, _newPassword!, _currentPassword))
            {
                _isSavingPassword = false;
                CloseEditor();
                Messages.Show("Password changed.");
                return;
            }

            ShowEditorError("Could not change your password. Check your current password.", RetryPasswordAsync);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not confirm the password change");
            ShowEditorError("Could not confirm the password change. Check your current password and try again.", RetryPasswordAsync);
        }
        finally
        {
            _isSavingPassword = false;
        }
    }

    private void ShowEditorError(string text, Func<Task>? retry = null, bool refocus = true)
    {
        if (_isDisposed) return;
        if (_editorError is not null) Messages.Close(_editorError);
        _focusField = refocus;
        _editorError = Messages.ShowError(text, retry is null ? null : () => InvokeAsync(retry));
    }

    private async Task RetryPasswordAsync()
    {
        await SavePasswordAsync();
        StateHasChanged();
    }

    private async Task RetryGiftAsync()
    {
        await RedeemGiftCode();
        StateHasChanged();
    }

    private async Task RedeemGiftCode()
    {
        if (_loggedUser is null || _userData is null || _isRedeemingGiftCode || string.IsNullOrWhiteSpace(_giftCode)) return;

        if (_editorError is not null) Messages.Close(_editorError);
        _isRedeemingGiftCode = true;
        try
        {
            using var response = await GiftCodeHttpClient.Redeem(_giftCode.Trim());
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode == 429)
                {
                    ShowEditorError("Too many redemption attempts. Please wait a few minutes before trying again.");
                    return;
                }
                var error = await ReadRedemptionErrorAsync(response.Content);
                ShowEditorError(string.IsNullOrWhiteSpace(error)
                    ? "This gift code could not be redeemed. Check the code and try again."
                    : error, RetryGiftAsync);
                return;
            }

            _giftCode = string.Empty;
            await RefreshPlanAsync();
            _isRedeemingGiftCode = false;
            CloseEditor();
            Messages.Show($"Gift code redeemed. Your lifetime {_userData.PricingLevel} plan is now active.");
        }
        catch (Exception ex)
        {
            if (!_isDisposed)
                Messages.ShowError("Could not confirm the updated plan. Check your plan before trying another code.",
                    () => InvokeAsync(ReloadAfterRedemptionAsync));
            // Code values are deliberately excluded from logs.
            Logger.LogError(ex, "Failed to redeem gift code for user {UserId}", _loggedUser.UserId);
        }
        finally
        {
            _isRedeemingGiftCode = false;
        }
    }

    private static async Task<string?> ReadRedemptionErrorAsync(HttpContent content)
    {
        var body = await content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;

        if (content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind == JsonValueKind.String)
                    return document.RootElement.GetString();
                if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
                if (document.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                    return detail.GetString();
                if (document.RootElement.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                    return title.GetString();
            }
            catch (JsonException)
            {
                return null;
            }

            return null;
        }

        return body;
    }

    private Task OnCurrencyChangedAsync(int id)
    {
        if (_editor == Editor.Benchmark || _savingPreference) return Task.CompletedTask;
        _focusCurrency = true;
        return SaveCurrencyAsync(id);
    }

    private Task SaveCurrencyAsync(int id, bool undo = false)
    {
        var currency = _currencies.FirstOrDefault(x => x.Id == id);
        if (currency is null || _loggedUser is null || id == _currencyId) return Task.CompletedTask;

        var previous = _currencyId;
        return SavePreferenceAsync("currency", $"Amounts are now in {currency.ShortName}.",
            () => UserService.UpdatePreferredCurrency(_loggedUser.UserId, id),
            () =>
            {
                _currencyId = id;
                UserSettingsService.SetCurrency(currency);
            },
            () => SaveCurrencyAsync(id, undo), undo ? null : () => SaveCurrencyAsync(previous, undo: true));
    }

    private Task SelectBenchmarkAsync(InstrumentSearchResultDto? benchmark)
    {
        if (_editor != Editor.Benchmark || _savingPreference) return Task.CompletedTask;
        CloseEditor();
        return SaveBenchmarkAsync(benchmark);
    }

    private Task SaveBenchmarkAsync(InstrumentSearchResultDto? benchmark, bool undo = false)
    {
        if (_loggedUser is null || !_benchmarkLoaded || benchmark?.ListingId == _benchmarkId) return Task.CompletedTask;

        var previous = _benchmark;
        var canUndo = !undo && (previous is not null || _benchmarkId is null);
        return SavePreferenceAsync("benchmark", $"Compared with {BenchmarkName(benchmark)}.",
            () => UserService.UpdatePreferredBenchmark(_loggedUser.UserId, benchmark?.ListingId),
            () =>
            {
                _benchmark = benchmark;
                _benchmarkId = benchmark?.ListingId;
                UserSettingsService.SetBenchmark(benchmark);
            },
            () => SaveBenchmarkAsync(benchmark, undo), canUndo ? () => SaveBenchmarkAsync(previous, undo: true) : null);
    }

    private async Task SavePreferenceAsync(string name, string success, Func<Task<bool>> save,
        Action apply, Func<Task> retry, Func<Task>? undo)
    {
        if (_savingPreference) return;
        if (_preferenceMessage is not null) Messages.Close(_preferenceMessage);
        _savingPreference = true;
        try
        {
            if (await save())
            {
                apply();
                _preferenceMessage = Messages.Show(success, undo is null || _isDisposed ? null : () => InvokeAsync(undo));
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not save {Preference}", name);
        }
        finally
        {
            _savingPreference = false;
            StateHasChanged();
        }

        _preferenceMessage = Messages.ShowError($"Could not save the {name}.", _isDisposed ? null : () => InvokeAsync(retry));
    }

    private string CurrentBenchmarkName => _benchmark is null && _benchmarkId is not null ? "Unavailable" : BenchmarkName(_benchmark);

    private static string BenchmarkName(InstrumentSearchResultDto? benchmark) =>
        benchmark is null ? "Polish inflation" : $"{benchmark.Ticker} — {benchmark.ExchangeName}";

    private async Task<IEnumerable<InstrumentSearchResultDto>> SearchBenchmarksAsync(string value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        try
        {
            var results = await InstrumentSearchHttpClient.SearchListingsAsync(value, cancellationToken: cancellationToken, throwOnFailure: true);
            if (!cancellationToken.IsCancellationRequested && _editor == Editor.Benchmark && _editorError is not null)
            {
                Messages.Close(_editorError);
                _editorError = null;
            }
            return results;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not search for benchmarks");
            if (_editor == Editor.Benchmark)
            {
                ShowEditorError("Could not search for benchmarks.", RetryBenchmarkSearchAsync, refocus: false);
            }
            return [];
        }
    }

    private async Task RetryBenchmarkSearchAsync()
    {
        if (_editor != Editor.Benchmark || _benchmarkSearch is null) return;
        await _benchmarkSearch.FocusAsync();
        await _benchmarkSearch.OpenMenuAsync();
    }

    private void OpenDeleteConfirmation()
    {
        _deleteConfirmation = null;
        _showDeleteConfirmation = true;
    }

    private void CloseDeleteConfirmation() => _showDeleteConfirmation = false;

    private async Task DeleteMyAccount()
    {
        if (_loggedUser is null || _isDeletingAccount || _deleteConfirmation != _requiredDeleteConfirmation) return;

        _isDeletingAccount = true;
        try
        {
            await Messages.SendDeletesAsync(TimeSpan.FromSeconds(5));
            if (!await UserService.Delete(_loggedUser.UserId))
            {
                CloseDeleteConfirmation();
                Messages.ShowError("Could not delete the account.", _isDisposed ? null : () => InvokeAsync(RetryDeleteAsync));
                return;
            }

        }
        catch (AdministratorProtectedException ex)
        {
            CloseDeleteConfirmation();
            Messages.ShowError(ex.Message);
            return;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not confirm account deletion");
            CloseDeleteConfirmation();
            Messages.ShowError("Could not confirm account deletion.", _isDisposed ? null : () => InvokeAsync(RetryDeleteAsync));
            return;
        }
        finally
        {
            _isDeletingAccount = false;
        }

        CloseDeleteConfirmation();
        await LoginService.Logout();
        NavigationManager.NavigateTo("/");
    }

    private Task RetryDeleteAsync()
    {
        OpenDeleteConfirmation();
        StateHasChanged();
        return Task.CompletedTask;
    }

    private Color GetStorageIndicatorColor() =>
        _recordCapacity?.GetStorageUsedPercentage() >= 80 ? Color.Error : Color.Primary;
}