using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using System.Text.Json;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

public partial class AssetInspector
{
    [Parameter, EditorRequired] public AssetDto Asset { get; set; } = null!;
    [Parameter] public IncompleteAssetItem? Entry { get; set; }
    [Parameter] public EventCallback<AssetDto> AssetChanged { get; set; }
    [Parameter] public EventCallback Deleted { get; set; }
    [Parameter] public EventCallback<bool> DirtyChanged { get; set; }
    [Parameter] public EventCallback<bool> BusyChanged { get; set; }
    [Inject] private AssetHttpClient Client { get; set; } = null!;
    [Inject] private CurrencyHttpClient CurrencyClient { get; set; } = null!;
    [Inject] private IDialogService Dialogs { get; set; } = null!;

    private AssetDto? _details;
    private AssetListingDto? _listing;
    private MarketDataSymbolDto? _symbol;
    private long? _openListingId;
    private string? _error;
    private string? _notice;
    private string? _baseline;
    private bool _busy;
    private bool _focusHeading = true;
    private bool _focusSymbol;
    private ElementReference _heading;
    private ElementReference _symbolInput;
    private IReadOnlyList<string> _currencies = [];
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

        try
        {
            _currencies = (await CurrencyClient.GetAll()).Select(x => x.ShortName).ToArray();
        }
        catch (Exception)
        {
            _notice = "Couldn’t load the configured currencies.";
        }
        await RefreshIssuesAsync(Asset);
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
    private static string? Currency(string? value) => string.Equals(value?.Trim(), "GBP.", StringComparison.OrdinalIgnoreCase) ? "GBX" : value?.Trim();
    private string? DraftValue() => _details is not null ? JsonSerializer.Serialize(_details)
        : _listing is not null ? JsonSerializer.Serialize(_listing)
        : _symbol is not null ? JsonSerializer.Serialize(_symbol) : null;

    private bool IsDirty => DraftValue() != _baseline;
    private Task MarkDirtyAsync() => DirtyChanged.InvokeAsync(IsDirty);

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
        _error = _notice = null;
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
        await EditListingAsync(new AssetListingDto
        {
            AssetId = Asset.Id,
            Ticker = result.Ticker,
            ExchangeMic = result.ExchangeMic ?? "",
            ExchangeName = result.ExchangeName ?? "",
            TradingCurrency = Currency(result.TradingCurrency) ?? "",
            ListingFigi = result.ListingFigi,
            IsPrimaryListing = Asset.Listings.Count == 0
        });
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
        _error = _notice = null;
        try { await action(); }
        catch (InvalidOperationException ex) { _error = ex.Message; }
        catch (Exception) { _error = "Couldn’t complete the lookup. Try again."; }
        finally { _busy = false; }
    }

    private Task SaveDetailsAsync()
    {
        var draft = _details!;
        if (string.IsNullOrWhiteSpace(draft.Name))
            return ValidationError("Enter a name.");
        if (draft.TotalExpenseRatio < 0)
            return ValidationError("Expense ratio cannot be negative.");

        return WriteAsync(() => Client.UpdateAsset(draft.Id, draft),
            current => current is not null && AssetAddGraph.AssetFields(current).Equals(AssetAddGraph.AssetFields(draft)),
            "Asset details saved.");
    }

    private Task SaveListingAsync()
    {
        var draft = _listing!;
        if (string.IsNullOrWhiteSpace(draft.Ticker) || string.IsNullOrWhiteSpace(draft.ExchangeMic) || string.IsNullOrWhiteSpace(draft.TradingCurrency))
            return ValidationError("Enter a ticker, exchange code and trading currency.");
        if (draft.PriceMultiplier <= 0m)
            return ValidationError("Price multiplier must be greater than zero.");
        draft.TradingCurrency = Currency(draft.TradingCurrency)!;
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
        var draft = _symbol!;
        if (string.IsNullOrWhiteSpace(draft.Symbol))
            return ValidationError("Enter a symbol.");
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
                && (check || x.IsPrimary == draft.IsPrimary)
                && (!expectedPrimary || x.IsPrimary)) == 1
                && (!replacement || sources.Any(x => x.Id == previous!.Id && !x.IsEnabled))
                && (!check || checkedResponse || replacement || !listing.MarketDataSymbols.Any(x => SameKey(x, draft) && x.IsEnabled));
        }, () => checkedResponse ? "Recent price found. Price source saved." : "Price source saved.", keepListing: true);
    }

    private Task DeleteAssetAsync() => DeleteAsync("Delete asset?", $"Delete {Asset.Name} and its listings and saved prices?",
        () => Client.DeleteAsset(Asset.Id), current => current is null, "Asset deleted.", deleteAsset: true);

    private Task DeleteListingAsync()
    {
        var listing = _listing!;
        if (Asset.Listings.Count <= 1)
            return Task.CompletedTask;
        return DeleteAsync("Delete listing?", $"Delete {listing.Ticker} and its saved prices?",
            () => Client.DeleteListing(listing.Id), current => current is not null && current.Listings.All(x => x.Id != listing.Id), "Listing deleted.");
    }

    private Task DeleteSymbolAsync()
    {
        var symbol = _symbol!;
        var listingId = _openListingId;
        return DeleteAsync("Delete price source?", $"Delete {symbol.Provider} · {symbol.Symbol}?",
            () => Client.DeleteSymbol(symbol.Id),
            current => current?.Listings.FirstOrDefault(x => x.Id == listingId)?.MarketDataSymbols.All(x => x.Id != symbol.Id) == true,
            "Price source deleted.", keepListing: true);
    }

    private async Task DeleteAsync(string title, string message, Func<Task> command, Func<AssetDto?, bool> matches,
        string notice, bool keepListing = false, bool deleteAsset = false)
    {
        if (_busy || await Dialogs.ShowMessageBoxAsync(title, message, yesText: "Delete", cancelText: "Cancel") != true)
            return;
        await WriteAsync(command, matches, () => notice, keepListing, deleteAsset);
    }

    private Task WriteAsync(Func<Task> command, Func<AssetDto?, bool> matches, string notice) =>
        WriteAsync(command, matches, () => notice);

    private async Task WriteAsync(Func<Task> command, Func<AssetDto?, bool> matches, Func<string> notice,
        bool keepListing = false, bool deleteAsset = false)
    {
        if (_busy)
            return;
        _busy = true;
        await BusyChanged.InvokeAsync(true);
        _error = _notice = null;
        try
        {
            try { await command(); }
            catch (AssetRequestRejectedException ex)
            {
                _error = ex.Message;
                if (ex.Reason == "saved-prices" && _symbol is not null)
                    _notice = "You can switch this source off under More.";
                await RefreshIssuesAsync(Asset);
                return;
            }
            catch (Exception)
            {
                // A failed response can follow a committed write. Reload before drawing a conclusion.
            }

            var loaded = await Client.ReadAsset(Asset.Id);
            if (!matches(loaded))
            {
                _error = "Couldn’t confirm the change. Review the saved data before trying again.";
                if (loaded is not null)
                    await RefreshIssuesAsync(loaded);
                return;
            }

            await ClearEditorAsync();
            if (!keepListing)
                _openListingId = null;
            _notice = notice();
            _focusHeading = true;
            if (deleteAsset)
                await Deleted.InvokeAsync();
            else if (loaded is not null)
            {
                await AssetChanged.InvokeAsync(loaded);
                await RefreshIssuesAsync(loaded);
            }
        }
        catch (Exception)
        {
            _error = "Couldn’t reload the asset to confirm the change.";
        }
        finally
        {
            _busy = false;
            await BusyChanged.InvokeAsync(false);
        }
    }

    private Task ValidationError(string message)
    {
        _error = message;
        return Task.CompletedTask;
    }

    private static bool SameKey(MarketDataSymbolDto a, MarketDataSymbolDto b) =>
        a.Provider == b.Provider && string.Equals(a.Symbol.Trim(), b.Symbol.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? Clean(string? field) => string.IsNullOrWhiteSpace(field) ? null : field.Trim();
    private sealed record DetailChange(string Name, string Before, string After, Action Apply)
    {
        public bool Selected { get; set; }
    }
}