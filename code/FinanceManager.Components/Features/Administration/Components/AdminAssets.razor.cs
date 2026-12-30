using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Assets.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

public sealed partial class AdminAssets : IAsyncDisposable
{
    private const int _pageSize = 20;
    private List<AssetDto>? _catalog;
    private IncompleteAssetPage? _queue;
    private AssetDto? _asset;
    private IncompleteAssetItem? _entry;
    private long? _assetId;
    private long _selection;
    private string? _catalogError;
    private string? _queueError;
    private string _search = "";
    private int _page = 1;
    private int _queueRequest;
    private bool _needsAttention;
    private bool _queueLoading;
    private bool _adding;
    private bool _loadingAsset;
    private bool _dirty;
    private bool _panelBusy;
    private bool _isPlacing;
    private bool _isPanelPlaced;
    private bool _isAttaching;
    private bool _isDisposed;
    private readonly SideCardPosition _sideCard = new();
    private ElementReference _root;
    private IJSObjectReference? _script;

    [Inject] private AssetHttpClient Client { get; set; } = null!;
    [Inject] private IDialogService Dialogs { get; set; } = null!;
    [Inject] private StatusMessages Messages { get; set; } = null!;
    [Inject] private IJSRuntime JS { get; set; } = null!;
    [SupplyParameterFromQuery(Name = "tab")] public string? Tab { get; set; }

    private string? Error => _catalogError ?? (_needsAttention ? _queueError : null);
    private bool PanelOpen => _adding || (_assetId is long id && !Messages.IsDeleted(("admin-asset", id)));
    private string AttentionLabel => _queue is null ? "Needs attention" : $"Needs attention · {VisibleQueueCount}";
    private IReadOnlyList<AssetDto> KnownAssets => _catalog?.Where(asset => !Messages.IsDeleted(("admin-asset", asset.Id))).ToArray() ?? [];
    private IReadOnlyList<AssetDto> FilteredAssets => KnownAssets.Where(asset =>
        asset.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)
        || asset.Isin?.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase) == true).ToArray();
    private IEnumerable<AssetDto> VisibleAssets => FilteredAssets.Skip((_page - 1) * _pageSize).Take(_pageSize);
    private IEnumerable<IncompleteAssetItem> VisibleQueue => _queue?.Items.Where(entry => !IsHidden(entry)) ?? [];
    private int VisibleQueueCount => _queue is IncompleteAssetPage queue ? queue.TotalCount - queue.Items.Count(IsHidden) : 0;
    private int PageCount => (int)Math.Ceiling((_needsAttention ? VisibleQueueCount : FilteredAssets.Count) / (double)_pageSize);

    private bool IsHidden(IncompleteAssetItem entry) => Messages.IsDeleted(("admin-asset", entry.AssetId)) ||
        (entry.ListingId is long id && Messages.IsDeleted(("admin-asset-listing", id)));

    protected override Task OnInitializedAsync()
    {
        Messages.Changed += OnMessagesChanged;
        _needsAttention = Tab is "incomplete";
        return ReloadAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _isAttaching = true;
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/Administration/Components/AdminAssets.razor.js");
            if (_isDisposed) return;
            _script = await module.InvokeAsync<IJSObjectReference>("attach", _root);
            _isAttaching = false;
            // The page was left while the script attached itself.
            if (_isDisposed) await DetachAsync();
        }
        if (_isPlacing && !_isAttaching && _script is not null)
        {
            _isPlacing = false;
            _isPanelPlaced = PanelOpen;
            await _script.InvokeVoidAsync("placed", _isPanelPlaced);
        }
    }

    private async Task ReloadAsync()
    {
        _catalogError = null;
        try
        {
            _catalog = (await Client.GetAssets()).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id).ToList();
        }
        catch (Exception)
        {
            _catalogError = "Couldn’t load assets.";
        }
        await RefreshQueueAsync();
    }

    private async Task RefreshQueueAsync()
    {
        var request = ++_queueRequest;
        _queueLoading = true;
        try
        {
            var queue = await Client.GetIncomplete(_needsAttention ? _page : 1, _needsAttention ? _search : null);
            if (request != _queueRequest)
                return;

            var lastPage = Math.Max(1, (queue.TotalCount + _pageSize - 1) / _pageSize);
            if (_needsAttention && _page > lastPage)
            {
                _page = lastPage;
                await RefreshQueueAsync();
                return;
            }
            _queue = queue;
            _queueError = null;
        }
        catch (Exception)
        {
            if (request == _queueRequest)
                _queueError = "Couldn’t load the assets that need attention.";
        }
        finally
        {
            if (request == _queueRequest)
                _queueLoading = false;
        }
    }

    private async Task SearchAsync(string? value)
    {
        _search = value ?? "";
        _page = 1;
        if (_needsAttention)
            await RefreshQueueAsync();
    }

    private Task SwitchAsync(bool needsAttention)
    {
        _needsAttention = needsAttention;
        return needsAttention ? SearchAsync(_search) : RefreshAfterSwitchAsync();
    }

    private Task RefreshAfterSwitchAsync()
    {
        _page = 1;
        return RefreshQueueAsync();
    }

    private async Task PageAsync(int page)
    {
        _page = page;
        if (_needsAttention)
            await RefreshQueueAsync();
    }

    private async Task<bool> CanLeaveAsync() =>
        !_panelBusy && (!_dirty || await Dialogs.ShowMessageBoxAsync("Discard changes?", "Your edits will be lost.",
            yesText: "Discard", cancelText: "Keep editing") == true);

    private async Task AddAsync()
    {
        if (_adding || !await CanLeaveAsync())
            return;

        _selection++;
        _loadingAsset = false;
        _assetId = null;
        _asset = null;
        _entry = null;
        _dirty = false;
        _adding = true;
        _isPlacing = true;
    }

    private Task OpenExistingAsync(long id) => OpenAsync(id);

    private async Task OpenAsync(long id, IncompleteAssetItem? entry = null)
    {
        if (_assetId == id && _entry?.ListingId == entry?.ListingId && (_entry is null) == (entry is null))
            return;
        if (!await CanLeaveAsync())
            return;

        _selection++;
        _adding = false;
        _dirty = false;
        _asset = null;
        _assetId = id;
        _entry = entry;
        _isPlacing = true;
        await LoadSelectedAsync();
    }

    private async Task LoadSelectedAsync()
    {
        if (_assetId is not long id)
            return;
        var selection = _selection;
        _loadingAsset = true;
        var result = await Client.GetAsset(id);
        if (!_isDisposed && _selection == selection)
        {
            _asset = result;
            _loadingAsset = false;
        }
    }

    private async Task CreatedAsync(AssetDto asset)
    {
        _assetId = asset.Id;
        _adding = false;
        _dirty = false;
        // The add card is replaced here, so it can no longer say that it is done.
        _panelBusy = false;
        if (!_isDisposed) Messages.Show("Asset saved.");
        await ApplyAssetAsync(asset);
    }

    private async Task ApplyAssetAsync(AssetDto asset)
    {
        if (_isDisposed) return;
        if (_assetId == asset.Id)
            _asset = asset;
        await ReloadAsync();
        StayInCatalog();
    }

    // A deleted asset can take the last page of the catalog with it.
    private void StayInCatalog()
    {
        if (_catalog is not null && !_needsAttention)
            _page = Math.Min(_page, Math.Max(PageCount, 1));
    }

    private Task SetDirty(bool dirty)
    {
        _dirty = dirty;
        return Task.CompletedTask;
    }

    private void SetPanelBusy(bool busy) => _panelBusy = busy;

    private async Task CloseAsync()
    {
        if (!PanelOpen || !await CanLeaveAsync())
            return;

        ResetPanel();
    }

    private void ResetPanel()
    {
        _selection++;
        _adding = _dirty = false;
        _isPlacing = true;
        _assetId = null;
        _asset = null;
        _entry = null;
    }

    private async Task DeletedAsync(long id)
    {
        if (_isDisposed) return;
        if (_assetId == id) ResetPanel();
        await ReloadAsync();
        _page = Math.Min(_page, Math.Max(PageCount, 1));
    }

    private void OnMessagesChanged()
    {
        if (_isDisposed) return;
        _ = InvokeAsync(() =>
        {
            _isPlacing |= _isPanelPlaced != PanelOpen;
            StayInCatalog();
            StateHasChanged();
        });
    }

    private Task HandleKey(KeyboardEventArgs args) => args.Key == "Escape" ? CloseAsync() : Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        Messages.Changed -= OnMessagesChanged;
        await DetachAsync();
    }

    private async Task DetachAsync()
    {
        if (_script is not IJSObjectReference script) return;
        _script = null;
        await script.InvokeVoidAsync("detach");
        await script.DisposeAsync();
    }

    private static string ListingLabel(IncompleteAssetItem entry) => entry.ListingId is null
        ? "No listing"
        : string.Join(" · ", new[] { entry.Ticker, entry.ExchangeMic, entry.TradingCurrency }.Where(x => !string.IsNullOrWhiteSpace(x)));
}