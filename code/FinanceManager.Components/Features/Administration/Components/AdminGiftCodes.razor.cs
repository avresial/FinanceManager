using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.GiftCodes;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;
using System.Net;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminGiftCodes : ComponentBase, IDisposable
{
    private const int _pageSize = 50;
    private List<GiftCodeDto> _giftCodes = [];
    private PricingLevel _pricingLevel = PricingLevel.Basic;
    private string? _note;
    private GeneratedGiftCode? _generated;
    private bool _hasLoadError;
    private bool _isDisposed;
    private bool _isLoading;
    private bool _isBusy;
    private bool _hasNextPage;
    private int _page;

    [Inject] public required GiftCodeHttpClient GiftCodeHttpClient { get; set; }
    [Inject] public required IJSRuntime JSRuntime { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required ILogger<AdminGiftCodes> Logger { get; set; }

    protected override Task OnInitializedAsync()
    {
        Messages.Changed += OnMessagesChanged;
        return LoadPageAsync();
    }

    public void Dispose()
    {
        _isDisposed = true;
        Messages.Changed -= OnMessagesChanged;
    }

    private void OnMessagesChanged() => _ = InvokeAsync(StateHasChanged);

    private async Task LoadPageAsync()
    {
        if (_isBusy || _isLoading) return;
        _isBusy = true;
        _isLoading = true;
        _hasLoadError = false;
        try
        {
            _giftCodes = await GiftCodeHttpClient.GetAdminGiftCodes(_page * _pageSize, _pageSize) ?? [];
            _hasNextPage = _giftCodes.Count == _pageSize;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load gift code audit page {Page}", _page + 1);
            if (_isDisposed) return;
            _hasLoadError = true;
            Messages.ShowError("Gift code history could not be loaded.", RefreshAsync);
        }
        finally
        {
            _isLoading = false;
            _isBusy = false;
        }
    }

    private async Task GenerateAsync()
    {
        if (_isBusy || _pricingLevel is not (PricingLevel.Basic or PricingLevel.Premium)) return;
        _generated = null;
        _isBusy = true;
        try
        {
            _generated = await GiftCodeHttpClient.Generate(new GenerateGiftCode(_pricingLevel, _note?.Trim()));
            _note = null;
            Messages.Show($"Generated a lifetime {_pricingLevel} gift code.");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to generate a {PricingLevel} gift code", _pricingLevel);
            Messages.ShowError("Gift code could not be generated. Please try again.");
            _isBusy = false;
            return;
        }
        _page = 0;
        try
        {
            await LoadPageWhileBusyAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Gift code was generated, but the audit list could not be refreshed");
            Messages.ShowError("The code was generated, but gift code history could not be refreshed.");
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async Task LoadPageWhileBusyAsync()
    {
        _giftCodes = await GiftCodeHttpClient.GetAdminGiftCodes(_page * _pageSize, _pageSize) ?? [];
        _hasNextPage = _giftCodes.Count == _pageSize;
    }

    private async Task CopyCodeAsync()
    {
        if (_generated is null) return;
        try
        {
            await JSRuntime.InvokeVoidAsync("navigator.clipboard.writeText", _generated.Code);
            Messages.Show("Gift code copied.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not copy a generated gift code to the clipboard");
            Messages.ShowError("Clipboard access failed. Select and copy the code manually.");
        }
    }

    private void Revoke(GiftCodeDto giftCode)
    {
        if (_isBusy || StateOf(giftCode) != GiftCodeState.Active) return;
        Messages.Delete(KeyOf(giftCode), $"Gift code ending in {giftCode.CodeSuffix}", async () =>
        {
            using var response = await GiftCodeHttpClient.Revoke(giftCode.Id);
            if (response.IsSuccessStatusCode) return null;
            Logger.LogWarning("Gift code revocation failed with status {StatusCode} for gift code {GiftCodeId}", response.StatusCode, giftCode.Id);
            if (response.StatusCode != HttpStatusCode.Conflict) return "The server could not do it.";
            // Somebody has redeemed or revoked it, which the list does not show yet.
            await RefreshAsync();
            return "It is no longer active.";
        }, RefreshAsync, verb: "revoke");
    }

    // A code the user has just revoked is shown so before the server knows, because Undo is still possible.
    private GiftCodeState StateOf(GiftCodeDto giftCode) =>
        giftCode.State == GiftCodeState.Active && Messages.IsDeleted(KeyOf(giftCode)) ? GiftCodeState.Revoked : giftCode.State;

    private static object KeyOf(GiftCodeDto giftCode) => ("gift-code", giftCode.Id);

    private async Task RefreshAsync()
    {
        if (_isDisposed) return;
        await LoadPageAsync();
        await InvokeAsync(StateHasChanged);
    }

    private async Task PreviousPageAsync()
    {
        if (_isBusy || _page == 0) return;
        _page--;
        await LoadPageAsync();
    }

    private async Task NextPageAsync()
    {
        if (_isBusy || !_hasNextPage) return;
        _page++;
        await LoadPageAsync();
    }

    private static Color GetStateColor(GiftCodeState state) => state switch
    {
        GiftCodeState.Active => Color.Success,
        GiftCodeState.Redeemed => Color.Info,
        GiftCodeState.Revoked => Color.Error,
        _ => Color.Default
    };

    private static string FormatMetadata(DateTime atUtc, int? userId) =>
        $"{atUtc.ToLocalTime():g} · user {userId?.ToString() ?? "unknown"}";
}