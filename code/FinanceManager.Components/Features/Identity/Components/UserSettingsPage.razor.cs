using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Models;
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
    private enum Editor { None, Currency, Benchmark, Password, GiftCode }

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
    private bool _sessionEnded;
    private bool IsInactive => _isDisposed || _sessionEnded;
    private bool _savingPreference;
    private bool _isSavingPassword;
    private bool _isRedeemingGiftCode;
    private bool _isPlanUnconfirmed;
    private bool IsSaving => _savingPreference || _isSavingPassword || _isRedeemingGiftCode;
    private string? _currentPassword;
    private string? _newPassword;
    private bool _showPasswords;
    private string? _fieldError;
    private bool _isNewPasswordRefused;
    private string _giftCode = string.Empty;
    private Editor _editor;
    private Editor _restoreFocus;
    private bool _focusField;
    private ElementReference _currencyButton;
    private ElementReference _firstField;
    private ElementReference _benchmarkButton;
    private ElementReference _passwordButton;
    private ElementReference _giftButton;
    private SettingPicker? _benchmarkPicker;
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
    [Inject] public required IDialogService DialogService { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required ILogger<UserSettingsPage> Logger { get; set; }

    protected override Task OnInitializedAsync()
    {
        LoginService.LogginStateChanged += OnLoginStateChanged;
        return LoadAsync();
    }

    private void OnLoginStateChanged(bool signedIn)
    {
        if (!signedIn) _sessionEnded = true;
    }

    private async Task LoadAsync()
    {
        _isLoadingPage = true;
        StateHasChanged();
        try
        {
            _loggedUser = await LoginService.GetLoggedUser();
            _userData = _loggedUser is null ? null : await UserService.GetUser(_loggedUser.UserId);
            if (IsInactive) return;
            if (_userData is null)
            {
                Messages.ShowError("Settings could not be loaded.", () => InvokeAsync(ReloadAsync));
                return;
            }

            _currencyId = _userData.PreferredCurrencyId;
            _benchmarkLoaded = false;
            StateHasChanged();
            await LoadPartsAsync(
                ("currencies", LoadCurrenciesAsync),
                ("the benchmark", LoadBenchmarkAsync),
                ("storage usage", LoadCapacityAsync),
                ("the address for AI apps", LoadMcpAddressAsync));
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load user settings");
            if (!IsInactive) Messages.ShowError("Settings could not be loaded.", () => InvokeAsync(ReloadAsync));
        }
        finally
        {
            _isLoadingPage = false;
        }
    }

    private async Task LoadPartsAsync(params (string Name, Func<Task> Load)[] parts)
    {
        if (IsInactive) return;
        _isLoadingPage = true;
        StateHasChanged();
        var results = await Task.WhenAll(parts.Select(async part =>
        {
            try
            {
                await part.Load();
                StateHasChanged();
                return true;
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Could not load {Setting}", part.Name);
                return false;
            }
        }));
        if (IsInactive) return;

        _isLoadingPage = false;
        var failed = parts.Where((_, index) => !results[index]).ToArray();
        if (failed.Length > 0)
            Messages.ShowError($"Could not load {string.Join(", ", failed.Select(part => part.Name))}.",
                () => InvokeAsync(() => LoadPartsAsync(failed)));

        StateHasChanged();
    }

    private async Task LoadCurrenciesAsync()
    {
        _currencies = await CurrencyHttpClient.GetAll();
        if (!_currencies.Any(currency => currency.Id == _currencyId))
            _currencyId = DefaultCurrency.PLN.Id;
        if (!IsInactive && _currencies.Find(currency => currency.Id == _currencyId) is Currency current)
            UserSettingsService.SetCurrency(current);
    }

    private async Task LoadBenchmarkAsync()
    {
        _benchmarkId = _userData!.PreferredBenchmarkListingId;
        var benchmark = _benchmarkId is long listingId
            ? await InstrumentSearchHttpClient.GetListingAsync(listingId, throwOnFailure: true)
            : null;
        if (IsInactive) return;
        _benchmark = benchmark;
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
        var address = discovery.GetProperty("mcp_endpoint").GetString();
        if (string.IsNullOrWhiteSpace(address))
            throw new InvalidOperationException("No address was returned.");
        _mcpAddress = address;
    }

    public void Dispose()
    {
        _isDisposed = true;
        LoginService.LogginStateChanged -= OnLoginStateChanged;
    }

    // A closed page no longer hears about a sign-out, so the user is compared as well.
    private async Task<bool> HasSessionEndedAsync() =>
        _sessionEnded || (await LoginService.GetLoggedUser())?.UserId != _loggedUser!.UserId;

    private async Task ReloadAsync()
    {
        await LoadAsync();
        StateHasChanged();
    }

    private async Task ReloadAfterRedemptionAsync()
    {
        CancelEditor();
        await LoadPartsAsync(("your updated plan", RefreshPlanAsync));
    }

    private async Task RefreshPlanAsync()
    {
        var refreshedUser = await UserService.GetUser(_loggedUser!.UserId)
            ?? throw new InvalidOperationException("No user was returned.");
        if (IsInactive) return;
        _userData = refreshedUser;
        _isPlanUnconfirmed = false;
        UserService.NotifyUserChanged(refreshedUser);
        await LoadCapacityAsync();
    }

    private async Task CopyAddressAsync()
    {
        if (_mcpAddress is null) return;
        try
        {
            await JS.InvokeVoidAsync("navigator.clipboard.writeText", _mcpAddress);
            if (!IsInactive) Messages.Show("Address copied.");
        }
        catch (JSException)
        {
            if (!IsInactive) Messages.ShowError("Could not copy the address.", CopyAddressAsync);
        }
    }

    // The address without its path, where a narrow line may break.
    private int McpPathStart => _mcpAddress!.LastIndexOf('/');

    private string? FeedbackClass => _fieldError is null ? null : "refused";

    private void ClearFieldError()
    {
        _fieldError = null;
        _isNewPasswordRefused = false;
    }

    private void CheckNewPassword()
    {
        if (string.IsNullOrEmpty(_newPassword) || NewPasswordRule.IsMet(_newPassword)) return;
        _fieldError = NewPasswordRule.Error;
        _isNewPasswordRefused = true;
    }

    private bool CanChangePassword => !string.IsNullOrEmpty(_currentPassword) &&
        _newPassword is string password && NewPasswordRule.IsMet(password);

    private void OpenEditor(Editor editor)
    {
        if (IsSaving) return;
        CloseEditor(restoreFocus: false);
        _editor = editor;
        _focusField = editor is Editor.Password or Editor.GiftCode;
    }

    private void CancelEditor() => CloseEditor(restoreFocus: true);

    private void CloseEditor(bool restoreFocus)
    {
        if (_isSavingPassword || _isRedeemingGiftCode) return;
        _restoreFocus = restoreFocus ? _editor : Editor.None;
        _editor = Editor.None;
        _focusField = false;
        _currentPassword = _newPassword = null;
        ClearFieldError();
        _showPasswords = false;
        _giftCode = string.Empty;
        CloseEditorError();
    }

    private void CloseEditorError()
    {
        if (_editorError is not null) Messages.Close(_editorError);
        _editorError = null;
    }

    private void HandleEditorKey(KeyboardEventArgs args)
    {
        if (args.Key == "Escape") CancelEditor();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusField)
        {
            _focusField = false;
            await _firstField.FocusAsync(preventScroll: true);
        }
        else if (_restoreFocus != Editor.None && !_savingPreference)
        {
            var button = _restoreFocus switch
            {
                Editor.Currency => _currencyButton,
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

        CloseEditorError();
        ClearFieldError();
        _isSavingPassword = true;
        StateHasChanged();
        try
        {
            var changed = await UserService.UpdatePassword(_loggedUser.UserId, _newPassword!, _currentPassword);
            if (IsInactive) return;
            if (changed)
            {
                _isSavingPassword = false;
                CancelEditor();
                Messages.Show("Password changed.");
                return;
            }

            _fieldError = "Check your current password.";
            _focusField = true;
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
        if (IsInactive) return;
        CloseEditorError();
        _focusField = refocus;
        _editorError = Messages.ShowError(text, retry is null ? null : () => InvokeAsync(retry));
    }

    private async Task RetryPasswordAsync()
    {
        await SavePasswordAsync();
        StateHasChanged();
    }

    private async Task RedeemGiftCode()
    {
        if (_loggedUser is null || _userData is null || _isRedeemingGiftCode || string.IsNullOrWhiteSpace(_giftCode)) return;

        CloseEditorError();
        ClearFieldError();
        _isRedeemingGiftCode = true;
        StateHasChanged();
        var isRedeemed = false;
        try
        {
            using var response = await GiftCodeHttpClient.Redeem(_giftCode.Trim());
            if (IsInactive) return;
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode >= 500) response.EnsureSuccessStatusCode();
                var error = (int)response.StatusCode == 429
                    ? "Too many attempts. Try again in a few minutes."
                    : await ReadRedemptionErrorAsync(response.Content);
                _fieldError = string.IsNullOrWhiteSpace(error) ? "Check the gift code and try again." : error;
                // An earlier attempt may have used the code before its answer was lost.
                if (_isPlanUnconfirmed) await LoadPartsAsync(("your plan", RefreshPlanAsync));
                _focusField = true;
                return;
            }

            isRedeemed = true;
            await RefreshPlanAsync();
            if (IsInactive) return;
            _isRedeemingGiftCode = false;
            CancelEditor();
            Messages.Show($"Gift code redeemed. Your lifetime {_userData.PricingLevel} plan is now active.");
        }
        catch (Exception ex)
        {
            _isPlanUnconfirmed = true;
            // A code works once, so sending it again is safe when nobody knows whether it arrived.
            if (!isRedeemed)
                ShowEditorError("Could not redeem the gift code.", RetryGiftCodeAsync);
            else
                ShowEditorError("The gift code is redeemed, but your updated plan could not be loaded.", ReloadAfterRedemptionAsync);
            // Code values are deliberately excluded from logs.
            Logger.LogError(ex, "Failed to redeem gift code for user {UserId}", _loggedUser.UserId);
        }
        finally
        {
            _isRedeemingGiftCode = false;
        }
    }

    private async Task RetryGiftCodeAsync()
    {
        await RedeemGiftCode();
        StateHasChanged();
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

    private static string CurrencyName(Currency? currency) =>
        currency is null ? string.Empty : CurrencySign(currency) is string sign ? $"{currency.ShortName} ({sign})" : currency.ShortName;

    // Some currencies have no sign of their own and repeat the name.
    private static string? CurrencySign(Currency currency) => currency.Symbol == currency.ShortName ? null : currency.Symbol;

    private Task<IReadOnlyList<SettingOption>?> FindCurrenciesAsync(string text, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SettingOption>?>([.. _currencies
            .Where(currency => CurrencyName(currency).Contains(text.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(currency => new SettingOption(currency.ShortName, CurrencySign(currency), currency.Id == _currencyId,
                () => ChooseAsync(() => SaveCurrencyAsync(currency.Id))))]);

    private Task ChooseAsync(Func<Task> save)
    {
        CancelEditor();
        var saving = save();
        // The picker calls this, so the page has to be told to close it: at once, not when the save is over.
        StateHasChanged();
        return saving;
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
        if (_savingPreference || IsInactive) return;
        if (_preferenceMessage is not null) Messages.Close(_preferenceMessage);
        _savingPreference = true;
        StateHasChanged();
        try
        {
            var saved = await save();
            if (_sessionEnded) return;
            if (_isDisposed)
            {
                // Other pages still need the new value.
                if (saved && !await HasSessionEndedAsync()) apply();
                return;
            }

            if (saved)
            {
                apply();
                _preferenceMessage = Messages.Show(success, undo is null ? null : () => InvokeAsync(undo));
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
            if (!IsInactive) StateHasChanged();
        }

        if (!IsInactive)
            _preferenceMessage = Messages.ShowError($"Could not save the {name}.", () => InvokeAsync(retry));
    }

    private string CurrentBenchmarkName => _benchmark is null && _benchmarkId is not null ? "Unavailable" : BenchmarkName(_benchmark);

    private static string BenchmarkName(InstrumentSearchResultDto? benchmark) =>
        benchmark is null ? "Polish inflation" : $"{benchmark.Ticker} — {benchmark.ExchangeName}";

    private async Task<IReadOnlyList<SettingOption>?> FindBenchmarksAsync(string text, CancellationToken cancellationToken)
    {
        text = text.Trim();
        // Without a text it offers the default and the current choice.
        if (text.Length == 0) return [.. new[] { null, _benchmark }.Distinct().Select(BenchmarkOption)];

        await Task.Delay(300, cancellationToken);
        try
        {
            var found = await InstrumentSearchHttpClient.SearchListingsAsync(text, cancellationToken: cancellationToken, throwOnFailure: true);
            cancellationToken.ThrowIfCancellationRequested();
            CloseEditorError();
            IEnumerable<InstrumentSearchResultDto?> inflation = BenchmarkName(null).Contains(text, StringComparison.OrdinalIgnoreCase) ? [null] : [];
            return [.. inflation.Concat(found).Select(BenchmarkOption)];
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(ex, "Could not search for benchmarks");
            ShowEditorError("Could not search for benchmarks.", () => _benchmarkPicker?.SearchAgainAsync() ?? Task.CompletedTask, refocus: false);
            return null;
        }
    }

    private SettingOption BenchmarkOption(InstrumentSearchResultDto? benchmark) =>
        new(benchmark?.Ticker ?? BenchmarkName(null), benchmark?.ExchangeName, benchmark?.ListingId == _benchmarkId,
            () => ChooseAsync(() => SaveBenchmarkAsync(benchmark)));

    private Task OpenDeleteConfirmation() =>
        DialogService.ShowAsync<DeleteAccountDialog>(string.Empty,
            new DialogParameters<DeleteAccountDialog> { { dialog => dialog.Delete, DeleteMyAccount } },
            new DialogOptions { BackdropClick = false, CloseOnEscapeKey = true });

    private async Task DeleteMyAccount()
    {
        if (_loggedUser is null) return;

        try
        {
            await Messages.SendDeletesAsync(TimeSpan.FromSeconds(5));
            var isDeleted = await UserService.Delete(_loggedUser.UserId);
            if (await HasSessionEndedAsync()) return;
            if (!isDeleted)
            {
                Messages.ShowError("Could not delete the account.", _isDisposed ? null : () => InvokeAsync(OpenDeleteConfirmation));
                return;
            }
        }
        catch (AdministratorProtectedException ex)
        {
            if (!await HasSessionEndedAsync()) Messages.ShowError(ex.Message);
            return;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not confirm account deletion");
            if (!await HasSessionEndedAsync()) Messages.ShowError("Could not confirm account deletion.", _isDisposed ? null : () => InvokeAsync(OpenDeleteConfirmation));
            return;
        }

        await LoginService.Logout();
        NavigationManager.NavigateTo("/");
    }

    private Color GetStorageIndicatorColor() =>
        _recordCapacity?.GetStorageUsedPercentage() >= 80 ? Color.Error : Color.Primary;
}