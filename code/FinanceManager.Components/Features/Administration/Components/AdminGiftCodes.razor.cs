using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.GiftCodes;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Net;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminGiftCodes : ComponentBase, IDisposable
{
    private const int _pageSize = 50;
    private static readonly PricingLevel[] _plans = [PricingLevel.Basic, PricingLevel.Premium];
    private readonly object _loadProblem = new();
    private List<GiftCodeDto> _giftCodes = [];
    private PricingLevel _pricingLevel = PricingLevel.Basic;
    private string? _note;
    private GeneratedGiftCode? _generated;
    private ElementReference _noteInput;
    private ElementReference _copyButton;
    private bool _focusNote;
    private bool _focusCopy;
    private CancellationTokenSource? _copyFeedback;
    private bool _copied;
    private bool _isDisposed;
    private bool _isLoading;
    private bool _isCreating;
    private bool _hasLoaded;
    private bool _hasNextPage;
    private int _page;
    private Task _pageLoad = Task.CompletedTask;
    private Task _creation = Task.CompletedTask;

    [Inject] public required GiftCodeHttpClient GiftCodeHttpClient { get; set; }
    [Inject] public required IJSRuntime JSRuntime { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required ILogger<AdminGiftCodes> Logger { get; set; }

    private bool IsBusy => _isCreating || _isLoading;

    protected override Task OnInitializedAsync()
    {
        Messages.Changed += OnMessagesChanged;
        return LoadPageAsync(0);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_isDisposed) return;
        if (_focusNote)
        {
            _focusNote = false;
            await _noteInput.FocusAsync(preventScroll: true);
        }
        else if (_focusCopy && _generated is not null && !Messages.IsDeleted(KeyOf(_generated.Details)))
        {
            _focusCopy = false;
            await _copyButton.FocusAsync(preventScroll: true);
        }
    }

    public void Dispose()
    {
        _isDisposed = true;
        Messages.Changed -= OnMessagesChanged;
        _generated = null;
        CancelCopyFeedback();
    }

    private void OnMessagesChanged() => _ = InvokeAsync(() =>
    {
        if (!_isDisposed) StateHasChanged();
    });

    private Task LoadPageAsync(int page)
    {
        if (IsBusy || _isDisposed) return Task.CompletedTask;
        _pageLoad = FetchPageAsync(page);
        return _pageLoad;
    }

    private async Task FetchPageAsync(int page)
    {
        _isLoading = true;
        try
        {
            // The extra record distinguishes an exactly full last page from a page with older codes.
            var result = await GiftCodeHttpClient.GetAdminGiftCodes(page * _pageSize, _pageSize + 1) ?? [];
            if (_isDisposed) return;

            _giftCodes = [.. result.Take(_pageSize)];
            _hasNextPage = result.Count > _pageSize;
            _page = page;
            _hasLoaded = true;
            if (_generated is not null && _giftCodes.Any(code =>
                    code.Id == _generated.Details.Id && code.State != GiftCodeState.Active))
                HideGeneratedCode();

            Messages.Settle(_loadProblem);
        }
        catch (Exception ex)
        {
            if (_isDisposed) return;
            Logger.LogError(ex, "Failed to load gift code page {Page}", page + 1);
            if (_hasLoaded)
                Messages.ShowError("Couldn't load the gift codes.", () => ReloadAsync(page), about: _loadProblem);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private Task GenerateAsync()
    {
        if (IsBusy || _isDisposed || _generated is not null) return Task.CompletedTask;
        _creation = CreateAsync();
        return _creation;
    }

    private async Task CreateAsync()
    {
        _isCreating = true;
        try
        {
            var generated = await GiftCodeHttpClient.Generate(new GenerateGiftCode(_pricingLevel, _note?.Trim()));
            if (_isDisposed) return;
            _generated = generated ?? throw new InvalidOperationException();
            _note = null;
            _focusCopy = true;
        }
        catch (Exception ex)
        {
            if (_isDisposed) return;
            Logger.LogError(ex, "Failed to create a {PricingLevel} gift code", _pricingLevel);
            Messages.ShowError("Couldn't create the gift code. Please try again.");
            return;
        }
        finally
        {
            _isCreating = false;
        }

        await LoadPageAsync(0);
    }

    private void Done()
    {
        HideGeneratedCode();
        _focusNote = true;
    }

    // Leaves the focus alone: a revoke ends seconds later, when the user may be typing elsewhere.
    private void HideGeneratedCode()
    {
        _generated = null;
        _focusCopy = false;
        CancelCopyFeedback();
    }

    private void CancelCopyFeedback()
    {
        var feedback = _copyFeedback;
        _copyFeedback = null;
        _copied = false;
        feedback?.Cancel();
    }

    private async Task CopyCodeAsync()
    {
        if (_isDisposed || _copyFeedback is not null || _generated is null ||
            Messages.IsDeleted(KeyOf(_generated.Details))) return;

        using var feedback = new CancellationTokenSource();
        _copyFeedback = feedback;
        try
        {
            await JSRuntime.InvokeVoidAsync("navigator.clipboard.writeText", feedback.Token, _generated.Code);
            if (feedback.IsCancellationRequested) return;

            _copied = true;
            StateHasChanged();
            await Task.Delay(TimeSpan.FromSeconds(2), feedback.Token);
        }
        catch (OperationCanceledException) when (feedback.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (feedback.IsCancellationRequested || _generated is null || Messages.IsDeleted(KeyOf(_generated.Details))) return;
            Logger.LogWarning("Could not copy a generated gift code to the clipboard");
            Messages.ShowError("Clipboard access failed. Select and copy the code manually.");
        }
        finally
        {
            if (_copyFeedback == feedback)
            {
                _copyFeedback = null;
                _copied = false;
            }
        }
    }

    private void Revoke(GiftCodeDto giftCode)
    {
        if (IsBusy || _isDisposed || StateOf(giftCode) != GiftCodeState.Active) return;
        Messages.Delete(KeyOf(giftCode), $"Gift code ending in {giftCode.CodeSuffix}", async () =>
        {
            using var response = await GiftCodeHttpClient.Revoke(giftCode.Id);
            if (response.IsSuccessStatusCode) return null;
            Logger.LogWarning("Gift code revocation failed with status {StatusCode} for gift code {GiftCodeId}", response.StatusCode, giftCode.Id);
            if (response.StatusCode != HttpStatusCode.Conflict) return "The server could not do it.";
            await RefreshAfterRevokeAsync(giftCode.Id);
            return "It is no longer active.";
        }, () => RefreshAfterRevokeAsync(giftCode.Id), verb: "revoke");
    }

    private GiftCodeState StateOf(GiftCodeDto giftCode) =>
        giftCode.State == GiftCodeState.Active && Messages.IsDeleted(KeyOf(giftCode)) ? GiftCodeState.Revoked : giftCode.State;

    private static object KeyOf(GiftCodeDto giftCode) => ("gift-code", giftCode.Id);

    private Task RefreshAsync() => ReloadAsync(_page);

    private Task ReloadAsync(int page) => InvokeAsync(async () =>
    {
        if (_isDisposed) return;
        var load = LoadPageAsync(page);
        StateHasChanged();
        await load;
        if (!_isDisposed) StateHasChanged();
    });

    private Task RefreshAfterRevokeAsync(long id) => InvokeAsync(async () =>
    {
        if (_isDisposed) return;
        if (_generated?.Details.Id == id)
        {
            HideGeneratedCode();
            StateHasChanged();
        }

        // A page cannot load while another request runs.
        await _creation;
        await _pageLoad;
        if (!_isDisposed) await RefreshAsync();
    });

    private static string DescribeState(GiftCodeDto code, GiftCodeState state) => state switch
    {
        GiftCodeState.Redeemed => DescribeEvent("Used", code.RedeemedAtUtc, code.RedeemedByUserId),
        GiftCodeState.Revoked => DescribeEvent("Revoked", code.RevokedAtUtc, code.RevokedByUserId),
        _ => "Unused"
    };

    private static string DescribeEvent(string label, DateTime? atUtc, int? userId) =>
        (atUtc is DateTime date ? $"{label} {ShortDate(date)}" : label) + UserSuffix(userId);

    private static string ShortDate(DateTime atUtc)
    {
        var local = atUtc.ToLocalTime();
        return local.Year == DateTime.Today.Year ? DateFormatter.FormatDayMonth(local) : DateFormatter.Format(local);
    }

    private static string CreatedTitle(GiftCodeDto code) =>
        DateFormatter.FormatDateTime(code.CreatedAtUtc.ToLocalTime()) + UserSuffix(code.CreatedByUserId);

    private static string UserSuffix(int? userId) => userId is int id ? $" · user {id}" : "";
}