using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using System.Net;
using System.Text.Json;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

public partial class AssetInspector : IDisposable
{
    [Parameter, EditorRequired] public AssetDto Asset { get; set; } = null!;
    [Parameter] public IncompleteAssetItem? Entry { get; set; }
    [Parameter] public EventCallback<AssetDto> AssetChanged { get; set; }
    [Parameter] public EventCallback<long> Deleted { get; set; }
    [Parameter] public EventCallback<bool> DirtyChanged { get; set; }
    [Parameter] public EventCallback<bool> BusyChanged { get; set; }
    [Inject] private AssetHttpClient Client { get; set; } = null!;
    [Inject] private CurrencyHttpClient CurrencyClient { get; set; } = null!;
    [Inject] private IDialogService Dialogs { get; set; } = null!;

    private AssetDto? _details;
    private AssetListingDto? _listing;
    private MarketDataSymbolDto? _symbol;
    private long? _openListingId;
    [Inject] private StatusMessages Messages { get; set; } = null!;

    private bool _isDisposed;
    private StatusMessage? _editorProblem;
    private string? _baseline;
    private readonly string _fieldPrefix = $"asset-{Guid.NewGuid():N}";
    private bool _checked;
    private bool _busy;
    private bool _focusHeading = true;
    private bool _focusSymbol;
    private ElementReference _heading;
    private ElementReference _symbolInput;
    private IReadOnlyList<string> _currencies = [];
    private bool _hasCurrencyError;
    private readonly Dictionary<long, IncompleteAssetItem> _listingIssues = [];
    private List<InstrumentDiscoveryResultDto>? _foundListings;
    private List<InstrumentDiscoveryResultDto>? _resumeFoundListings;
    private List<InstrumentDiscoveryResultDto>? _detailsMatches;
    private List<DetailChange>? _detailChanges;
    private List<MarketDataSymbolResolution>? _symbolResults;

    private bool RequiresPriceCheck => _symbol is
    {
        IsEnabled: true, Provider:
        MarketDataProvider.AlphaVantage or MarketDataProvider.TwelveData or MarketDataProvider.Eodhd
    };

    protected override async Task OnInitializedAsync()
    {
        Messages.Changed += OnMessagesChanged;
        if (Entry?.ListingId is long listingId)
        {
            _listingIssues[listingId] = Entry;
            var listing = Asset.Listings.FirstOrDefault(x => x.Id == listingId);
            if (listing is not null)
            {
                if (Entry.MissingVenue || Entry.MissingCurrency)
                    await EditListingAsync(listing);
                else if (Entry.NoEnabledSymbol || Entry.AllSymbolsFailing || Entry.StalePrice)
                {
                    var active = listing.MarketDataSymbols.Where(x => x.IsEnabled).OrderByDescending(x => x.IsPrimary).FirstOrDefault();
                    await EditSymbolAsync(listing, active);
                }
                else
                    await EditDetailsAsync();
            }
        }
        else if (Entry is not null && Asset.Listings.Count == 0)
            await AddListingAsync();

        await LoadCurrenciesAsync();
        await RefreshIssuesAsync(Asset);
    }

    private async Task LoadCurrenciesAsync()
    {
        try
        {
            _currencies = (await CurrencyClient.GetAll()).Select(x => x.ShortName).ToArray();
            _hasCurrencyError = false;
        }
        catch (Exception)
        {
            _hasCurrencyError = true;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusSymbol && _symbol is not null)
        {
            _focusSymbol = _focusHeading = false;
            await _symbolInput.FocusAsync(preventScroll: true);
        }
        else if (_focusHeading)
        {
            _focusHeading = false;
            await _heading.FocusAsync(preventScroll: true);
        }
    }

    private async Task RefreshIssuesAsync(AssetDto asset)
    {
        if (asset.Listings.Count == 0)
            return;

        var found = new Dictionary<long, IncompleteAssetItem>();
        try
        {
            for (var page = 1; ; page++)
            {
                var response = await Client.GetIncomplete(page, asset.Name.Length <= 200 ? asset.Name : asset.Name[..200]);
                foreach (var row in response.Items)
                {
                    if (row.AssetId == asset.Id && row.ListingId is long listingId)
                        found[listingId] = row;
                }
                if (page * response.PageSize >= response.TotalCount || response.Items.Count == 0)
                    break;
            }
        }
        catch (Exception)
        {
            return;
        }

        _listingIssues.Clear();
        foreach (var (id, issue) in found)
            _listingIssues[id] = issue;
    }

    private static string Exchange(AssetListingDto listing) =>
        string.IsNullOrWhiteSpace(listing.ExchangeName) ? listing.ExchangeMic : listing.ExchangeName;

    private static T Copy<T>(T dto) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(dto))!;
    private static string? Currency(string? value) => string.Equals(value?.Trim(), "GBP.", StringComparison.OrdinalIgnoreCase) ? "GBX" : Clean(value);
    private string? DraftValue() => _details is not null ? JsonSerializer.Serialize(_details)
        : _listing is not null ? JsonSerializer.Serialize(_listing)
        : _symbol is not null ? JsonSerializer.Serialize(_symbol) : null;

    // Shown from the first refused save on, so each correction removes its own message.
    private AssetFieldIssues Issues => _checked ? new(_fieldPrefix, FindIssues()) : AssetFieldIssues.None;

    private IEnumerable<AssetAddIssue> FindIssues()
    {
        if (_details is not null)
            return AssetAddValidator.DetailsIssues(_details);
        // Older listings can lack an exchange name and must stay editable; a new one needs it.
        if (_listing is not null)
            return AssetAddValidator.ListingIssues(_listing).Where(x => _listing.Id == 0 || x.Field != "exchange-name");
        return _symbol is not null && string.IsNullOrWhiteSpace(_symbol.Symbol) ? [new("symbol", "Enter a symbol.")] : [];
    }

    private bool IsValid()
    {
        _checked = FindIssues().Any();
        ClearProblem();
        return !_checked;
    }

    private bool IsDirty => DraftValue() != _baseline;
    private Task MarkDirtyAsync()
    {
        ClearProblem();
        return DirtyChanged.InvokeAsync(IsDirty);
    }

    private async Task<bool> LeaveEditorAsync()
    {
        if (_busy)
            return false;
        if (IsDirty && await Dialogs.ShowMessageBoxAsync("Discard changes?", "Your edits will be lost.",
                yesText: "Discard", cancelText: "Keep editing") != true)
            return false;
        await ClearEditorAsync();
        return true;
    }

    private async Task ClearEditorAsync()
    {
        _details = null;
        _listing = null;
        _symbol = null;
        _detailsMatches = null;
        _detailChanges = null;
        _symbolResults = null;
        _foundListings = _resumeFoundListings = null;
        _baseline = null;
        _checked = false;
        ClearProblem();
        await MarkDirtyAsync();
    }

    private async Task CancelAsync()
    {
        var results = _resumeFoundListings;
        if (await LeaveEditorAsync())
        {
            _openListingId = null;
            _foundListings = results;
        }
    }

    private async Task CancelSymbolAsync() => await LeaveEditorAsync();

    private async Task EditDetailsAsync()
    {
        if (!await LeaveEditorAsync())
            return;
        _openListingId = null;
        _details = Copy(Asset);
        _baseline = DraftValue();
        _focusHeading = true;
    }

    private async Task OpenListingAsync(AssetListingDto listing)
    {
        if (!await LeaveEditorAsync())
            return;
        _openListingId = _openListingId == listing.Id ? null : listing.Id;
    }

    private async Task ShowSourcesAsync()
    {
        var id = _listing?.Id;
        if (await LeaveEditorAsync())
            _openListingId = id;
    }

    private async Task EditListingAsync(AssetListingDto listing)
    {
        if (!await LeaveEditorAsync())
            return;
        _openListingId = listing.Id;
        _listing = Copy(listing);
        _baseline = DraftValue();
    }

    private Task AddListingAsync() => EditListingAsync(new AssetListingDto { AssetId = Asset.Id, IsPrimaryListing = Asset.Listings.Count == 0 });

    private async Task UseListingAsync(InstrumentDiscoveryResultDto result)
    {
        var results = _foundListings;
        var listing = new AssetListingDto
        {
            AssetId = Asset.Id,
            Ticker = result.Ticker,
            ExchangeMic = result.ExchangeMic ?? "",
            ExchangeName = result.ExchangeName ?? "",
            ListingFigi = result.ListingFigi,
            IsPrimaryListing = Asset.Listings.Count == 0
        };
        AssetAddNormalizer.ApplyCurrency(listing, result.TradingCurrency);
        await EditListingAsync(listing);
        _resumeFoundListings = results;
    }

    private async Task EditSymbolAsync(AssetListingDto listing, MarketDataSymbolDto? source)
    {
        if (!await LeaveEditorAsync())
            return;
        _openListingId = listing.Id;
        _symbol = source is null ? new MarketDataSymbolDto { AssetListingId = listing.Id, Currency = listing.TradingCurrency } : Copy(source);
        _baseline = DraftValue();
        _focusSymbol = true;
    }

    private async Task FindListingsAsync()
    {
        if (await LeaveEditorAsync())
        {
            _openListingId = null;
            await LookupAsync(async () => _foundListings = await Client.FindExternalListings(Asset));
        }
    }

    private Task SearchDetailsAsync() => LookupAsync(async () =>
    {
        var query = Asset.Isin ?? Asset.Listings.FirstOrDefault()?.Ticker ?? Asset.Name;
        _detailChanges = null;
        _detailsMatches = await Client.SearchExternal(query);
    });

    private Task ReviewDetailsAsync(InstrumentDiscoveryResultDto match) => LookupAsync(async () =>
    {
        var proposed = (await Client.GetExternalDraft(match)).Asset;
        var draft = _details!;
        _detailsMatches = null;
        _detailChanges = [];
        Offer("Name", draft.Name, proposed.Name, () => draft.Name = proposed.Name);
        if (!string.IsNullOrWhiteSpace(match.SecurityType) && proposed.Type != AssetType.Other)
            Offer("Type", draft.Type.ToString(), proposed.Type.ToString(), () => draft.Type = proposed.Type);
        Offer("ISIN", draft.Isin, proposed.Isin, () => draft.Isin = proposed.Isin);
        Offer("Share-class FIGI", draft.ShareClassFigi, proposed.ShareClassFigi, () => draft.ShareClassFigi = proposed.ShareClassFigi);
        Offer("Composite FIGI", draft.CompositeFigi, proposed.CompositeFigi, () => draft.CompositeFigi = proposed.CompositeFigi);
    });

    private void Offer(string name, string? before, string? after, Action apply)
    {
        if (!string.IsNullOrWhiteSpace(after) && !string.Equals(before, after, StringComparison.Ordinal))
            _detailChanges!.Add(new DetailChange(name, before ?? "Empty", after, apply) { Selected = string.IsNullOrWhiteSpace(before) });
    }

    private async Task ApplyDetailsAsync()
    {
        foreach (var change in _detailChanges!.Where(x => x.Selected))
            change.Apply();
        _detailChanges = null;
        await MarkDirtyAsync();
    }

    private Task FindSymbolsAsync() => LookupAsync(async () =>
    {
        var listing = Asset.Listings.Single(x => x.Id == _openListingId);
        _symbolResults = await Client.FindExternalSymbols(new InstrumentDiscoveryResultDto
        {
            Ticker = listing.Ticker,
            ExchangeMic = listing.ExchangeMic,
            ExchangeName = listing.ExchangeName,
            TradingCurrency = listing.TradingCurrency,
            ListingFigi = listing.ListingFigi
        }, listing.Id);
    });

    private async Task UseSymbolAsync(MarketDataSymbolResolution result)
    {
        _symbol!.Provider = result.Provider;
        _symbol.Symbol = result.Symbol!;
        _symbol.ProviderExchangeCode = result.ExchangeCode;
        _symbol.Currency = Currency(result.Currency) ?? _symbol.Currency;
        _symbolResults = null;
        await MarkDirtyAsync();
    }

    private async Task LookupAsync(Func<Task> action)
    {
        if (_busy)
            return;
        _busy = true;
        ClearProblem();
        try { await action(); }
        catch (InvalidOperationException ex) { ShowError(ex.Message, () => LookupAsync(action)); }
        catch (Exception) { ShowError("Couldn’t complete the lookup.", () => LookupAsync(action)); }
        finally { _busy = false; }
    }

    private Task SaveDetailsAsync()
    {
        if (!IsValid())
            return Task.CompletedTask;
        var draft = _details!;
        return WriteAsync(() => Client.UpdateAsset(draft.Id, draft),
            current => current is not null && AssetAddGraph.AssetFields(current).Equals(AssetAddGraph.AssetFields(draft)),
            "Asset details saved.");
    }

    private Task SaveListingAsync()
    {
        if (!IsValid())
            return Task.CompletedTask;
        var draft = AssetAddNormalizer.Listing(_listing!);
        var previousIds = Asset.Listings.Select(x => x.Id).ToHashSet();
        return WriteAsync(
            async () =>
            {
                if (draft.Id > 0) await Client.UpdateListing(draft.Id, draft);
                else await Client.CreateListing(Asset.Id, draft);
            },
            current => current?.Listings.Count(x => (draft.Id > 0 ? x.Id == draft.Id : !previousIds.Contains(x.Id))
                && AssetAddGraph.ListingFields(x).Equals(AssetAddGraph.ListingFields(draft))) == 1,
            "Listing saved.");
    }

    private Task SaveSymbolAsync()
    {
        if (!IsValid())
            return Task.CompletedTask;
        var draft = Copy(_symbol!);
        var listing = Asset.Listings.Single(x => x.Id == _openListingId);
        var previous = listing.MarketDataSymbols.FirstOrDefault(x => x.Id == draft.Id);
        var check = RequiresPriceCheck;
        var replacement = check && previous is not null && !SameKey(previous, draft);
        if (check && (string.IsNullOrWhiteSpace(listing.ExchangeMic) || string.IsNullOrWhiteSpace(listing.TradingCurrency)))
            return ValidationError("Save the listing’s exchange and currency before checking a price source.");
        draft.Currency = check ? listing.TradingCurrency : Currency(draft.Currency);
        var expectedPrimary = replacement && previous!.IsPrimary;
        var checkedResponse = false;

        return WriteAsync(async () =>
        {
            if (check)
            {
                await Client.ValidateQueueSymbol(listing.Id, draft, replaceSymbolId: replacement ? previous!.Id : null);
                checkedResponse = true;
            }
            else if (draft.Id > 0)
                await Client.UpdateSymbol(draft.Id, draft);
            else
                await Client.CreateSymbol(listing.Id, draft);
        }, current =>
        {
            var sources = current?.Listings.SingleOrDefault(x => x.Id == listing.Id)?.MarketDataSymbols ?? [];
            return sources.Count(x => SameKey(x, draft) && x.IsEnabled == draft.IsEnabled
                && Currency(x.Currency) == Currency(draft.Currency)
                && Clean(x.ProviderExchangeCode) == Clean(draft.ProviderExchangeCode)
                && Clean(x.ProviderInstrumentId) == Clean(draft.ProviderInstrumentId)
                && (check || x.IsPrimary == draft.IsPrimary)) == 1
                // The server gives primary to the new source, unless another enabled source already has it.
                && (!expectedPrimary || sources.Any(x => (x.Id != previous!.Id || SameKey(x, draft)) && x.IsPrimary && x.IsEnabled))
                && (!replacement || sources.Any(x => x.Id == previous!.Id && (!x.IsEnabled || SameKey(x, draft))))
                && (!check || checkedResponse || replacement || !listing.MarketDataSymbols.Any(x => SameKey(x, draft) && x.IsEnabled));
        }, () => checkedResponse ? "Recent price found. Price source saved." : "Price source saved.", keepListing: true);
    }

    private async Task DeleteAssetAsync()
    {
        if (_busy) return;

        var asset = Asset;
        if (asset.Listings.Count == 0)
        {
            var client = Client;
            var (deleted, changed) = (Deleted, AssetChanged);
            Messages.Delete(("admin-asset", asset.Id), asset.Name, () => DeleteOnServerAsync(DeleteEmptyAsync), () => deleted.InvokeAsync(asset.Id));
            return;

            // Nobody was asked about listings, so one that was added since stops the delete, and the card shows it.
            async Task DeleteEmptyAsync()
            {
                try { await client.DeleteAsset(asset.Id, onlyEmpty: true); }
                catch (AssetRequestRejectedException ex) when (ex.Reason == "listings")
                {
                    if (await client.GetAsset(asset.Id) is AssetDto current) await changed.InvokeAsync(current);
                    throw;
                }
            }
        }

        if (await Dialogs.ShowMessageBoxAsync("Delete asset?", $"Delete {asset.Name} and its listings and saved prices?",
                yesText: "Delete", cancelText: "Cancel") == true && !_isDisposed)
            await WriteAsync(() => Client.DeleteAsset(asset.Id), current => current is null, () => "Asset deleted.", deleteAsset: true);
    }

    private async Task DeleteListingAsync()
    {
        if (_busy || _listing is not { } listing || VisibleListings.Count() <= 1) return;
        await ClearEditorAsync();
        _openListingId = null;
        var client = Client;
        Messages.Delete(("admin-asset-listing", listing.Id), listing.Ticker,
            () => DeleteOnServerAsync(() => client.DeleteListing(listing.Id)), RefreshAfterDeleteAsync);
    }

    private async Task DeleteSymbolAsync()
    {
        if (_busy || _symbol is not { } symbol) return;
        await ClearEditorAsync();
        var client = Client;
        Messages.Delete(("admin-price-source", symbol.Id), $"{symbol.Provider} · {symbol.Symbol}",
            () => DeleteOnServerAsync(() => client.DeleteSymbol(symbol.Id), "You can switch this source off under More."), RefreshAfterDeleteAsync);
    }

    private static async Task<string?> DeleteOnServerAsync(Func<Task> command, string? savedPriceHint = null)
    {
        try { await command(); return null; }
        catch (AssetRequestRejectedException ex) when (ex.Reason == "not-found")
        {
            return null;
        }
        catch (AssetRequestRejectedException ex)
        {
            return ex.Reason == "saved-prices" && savedPriceHint is not null ? $"{ex.Message} {savedPriceHint}" : ex.Message;
        }
    }

    private Task RefreshAfterDeleteAsync() => _isDisposed ? Task.CompletedTask : InvokeAsync(async () =>
    {
        AssetDto? current;
        try { current = await Client.ReadAsset(Asset.Id); }
        catch (Exception)
        {
            ShowError("Deleted, but the asset couldn’t be reloaded.", RefreshAfterDeleteAsync);
            return;
        }
        if (_isDisposed || current is null) return;
        await AssetChanged.InvokeAsync(current);
        await RefreshIssuesAsync(current);
        if (!_isDisposed) StateHasChanged();
    });

    private IEnumerable<AssetListingDto> VisibleListings =>
        Asset.Listings.Where(listing => !Messages.IsDeleted(("admin-asset-listing", listing.Id)));

    private IEnumerable<MarketDataSymbolDto> VisibleSymbols(AssetListingDto listing) =>
        listing.MarketDataSymbols.Where(symbol => !Messages.IsDeleted(("admin-price-source", symbol.Id)));

    private Task WriteAsync(Func<Task> command, Func<AssetDto?, bool> matches, string notice) =>
        WriteAsync(command, matches, () => notice);

    private async Task WriteAsync(Func<Task> command, Func<AssetDto?, bool> matches, Func<string> notice,
        bool keepListing = false, bool deleteAsset = false)
    {
        Task Retry() => WriteAsync(command, matches, notice, keepListing, deleteAsset);
        await WhileBusyAsync(async () =>
        {
            string? refusal = null;
            if (!await Messages.SendDeletesAsync()) return;
            // Read only now: a delete that was still held has just changed it.
            var asset = Asset;
            try { await command(); }
            catch (AssetRequestRejectedException ex) when (deleteAsset && ex.Reason == "not-found")
            {
                // It is already gone. Confirm through the same read as a successful delete.
            }
            catch (AssetRequestRejectedException ex)
            {
                ShowError(ex.Message, Retry);
                await RefreshIssuesAsync(Asset);
                return;
            }
            catch (Exception ex)
            {
                // A failed response can follow a committed write. Reload before drawing a conclusion.
                // A gateway can answer while the server is still working, so its answers settle nothing.
                if (ex is HttpRequestException
                    {
                        StatusCode: not (null or HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway
                        or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                    }) refusal = "The server couldn’t save the change. The saved data is unchanged.";
            }

            await ConfirmWriteAsync(asset, refusal);
        });

        async Task ConfirmWriteAsync(AssetDto asset, string? rejected)
        {
            AssetDto? loaded;
            try { loaded = await Client.ReadAsset(asset.Id); }
            catch (Exception)
            {
                ShowError("Couldn’t reload the asset to confirm the change.", ConfirmAgain);
                return;
            }

            if (_isDisposed) return;
            if (!matches(loaded))
            {
                // With no definite answer, retry the read so a create cannot be sent twice.
                var unchanged = rejected is not null && loaded is not null && JsonSerializer.Serialize(loaded) == JsonSerializer.Serialize(asset);
                ShowError(unchanged ? rejected! : "Couldn’t confirm the change. Review the saved data before trying again.",
                    unchanged ? Retry : ConfirmAgain);
                if (loaded is not null)
                    await RefreshIssuesAsync(loaded);
                return;
            }

            await ClearEditorAsync();
            if (!keepListing)
                _openListingId = null;
            Messages.Show(notice());
            _focusHeading = true;
            if (deleteAsset)
                await Deleted.InvokeAsync(asset.Id);
            else if (loaded is not null)
            {
                await AssetChanged.InvokeAsync(loaded);
                await RefreshIssuesAsync(loaded);
            }

            Task ConfirmAgain() => WhileBusyAsync(() => ConfirmWriteAsync(asset, rejected));
        }
    }

    // Nothing can be typed meanwhile: what is confirmed at the end closes the editor.
    private async Task WhileBusyAsync(Func<Task> action)
    {
        if (_isDisposed || _busy) return;
        _busy = true;
        ClearProblem();
        StateHasChanged();
        await BusyChanged.InvokeAsync(true);
        try
        {
            await action();
        }
        finally
        {
            _busy = false;
            // Also when the page has closed this card because the asset is gone: it stays locked otherwise.
            await BusyChanged.InvokeAsync(false);
        }
    }

    private Task ValidationError(string message)
    {
        ShowError(message);
        return Task.CompletedTask;
    }

    private void ShowError(string text, Func<Task>? retry = null)
    {
        if (_isDisposed) return;
        _editorProblem = Messages.ShowError(text, retry is null ? null : () => InvokeAsync(async () =>
        {
            if (_isDisposed) return;
            await retry();
            if (!_isDisposed) StateHasChanged();
        }));
    }

    private void ClearProblem()
    {
        if (_editorProblem is not { } problem) return;
        _editorProblem = null;
        Messages.Close(problem);
    }

    private void OnMessagesChanged()
    {
        if (!_isDisposed) _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        _isDisposed = true;
        Messages.Changed -= OnMessagesChanged;
        ClearProblem();
    }

    private static bool SameKey(MarketDataSymbolDto a, MarketDataSymbolDto b) =>
        a.Provider == b.Provider && string.Equals(a.Symbol.Trim(), b.Symbol.Trim(), StringComparison.Ordinal);

    private static string? Clean(string? field) => string.IsNullOrWhiteSpace(field) ? null : field.Trim();
    private sealed record DetailChange(string Name, string Before, string After, Action Apply)
    {
        public bool Selected { get; set; }
    }
}