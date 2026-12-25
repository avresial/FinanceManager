using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>
/// Add-asset card beside the Assets list: search the external catalog or enter manually, tick the listings to create,
/// review them and create the whole graph in one request. The parent owns the shell and its close/back control.
/// The card reports dirty only for values the user typed or edited, never for picking a result.
/// </summary>
public partial class AssetAddCard : ComponentBase, IDisposable
{
    [Parameter, EditorRequired] public IReadOnlyList<AssetDto> Catalog { get; set; } = [];
    [Parameter] public EventCallback<long> OnOpenExisting { get; set; }
    [Parameter] public EventCallback<AssetDto> OnCreated { get; set; }
    [Parameter] public EventCallback<bool> DirtyChanged { get; set; }
    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Inject] public required AssetHttpClient Client { get; set; }
    [Inject] public required CurrencyHttpClient CurrencyClient { get; set; }
    [Inject] public required ILogger<AssetAddCard> Logger { get; set; }
    [Inject] public required IDialogService Dialogs { get; set; }
    [Inject] private StatusMessages Messages { get; set; } = null!;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly string _fieldPrefix = $"asset-{Guid.NewGuid():N}";
    private AssetAddStep _step = AssetAddStep.Search;
    private AssetAddDraft _draft = AssetAddDraft.Blank();
    private bool _dirty;
    private bool _busy;
    private string _query = string.Empty;
    private List<InstrumentDiscoveryResultDto> _results = [];
    private bool _searched;
    private StatusMessage? _feedback;
    private bool _isDisposed;
    private List<string> _currencies = [];
    private AssetAddListing? _removed;
    private bool _hasCurrencyError;
    private IReadOnlyList<AssetAddIssue> _issues = [];
    private AssetAddSaveState _saveState;
    private AssetDto? _submitted;
    private HashSet<long> _catalogIdsAtSubmit = [];

    private bool IsBusy => _busy || _saveState is AssetAddSaveState.Saving or AssetAddSaveState.Checking;

    protected override Task OnInitializedAsync() => LoadCurrenciesAsync();

    private async Task LoadCurrenciesAsync()
    {
        try
        {
            _currencies = (await CurrencyClient.GetAll(_lifetime.Token)).Select(x => x.ShortName).ToList();
            _hasCurrencyError = false;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Pence units and the draft's own currencies still appear, so the card stays usable.
            _hasCurrencyError = true;
            Logger.LogWarning(ex, "Could not load currencies for the add-asset card.");
        }
    }

    private Task SearchKeyDown(KeyboardEventArgs args) => args.Key == "Enter" ? Search() : Task.CompletedTask;

    private async Task Search()
    {
        if (string.IsNullOrWhiteSpace(_query)) return;
        await Run(async () =>
        {
            _results = await Client.SearchExternal(_query.Trim(), _lifetime.Token);
            _searched = true;
        }, Search);
    }

    private async Task Choose(InstrumentDiscoveryResultDto result)
    {
        if (await CanReplaceDraftAsync())
            await LoadExternalDraftAsync(result);
    }

    private Task LoadExternalDraftAsync(InstrumentDiscoveryResultDto result) => Run(async () =>
    {
        var external = await Client.GetExternalDraft(result, _lifetime.Token);
        // A draft that resolves to an asset already in the catalog opens that asset rather than creating a copy.
        if (AssetAddCatalog.FindExisting(external.Asset.Isin, external.Asset.ShareClassFigi, Catalog) is AssetDto existing)
        {
            await OnOpenExisting.InvokeAsync(existing.Id);
            return;
        }
        await ReplaceDraft(AssetAddDraft.FromExternal(external, result));
    }, () => Choose(result));

    private async Task EnterManually()
    {
        if (await CanReplaceDraftAsync())
            await ReplaceDraft(AssetAddDraft.Blank());
    }

    private async Task<bool> CanReplaceDraftAsync() =>
        !_dirty || await Dialogs.ShowMessageBoxAsync("Discard changes?", "Your edits will be lost.",
            yesText: "Discard", cancelText: "Keep editing") == true;

    private async Task ToggleCandidate(AssetAddListing item, bool selected)
    {
        item.Selected = selected;
        if (selected && AssetAddValidator.MissingListingFields(item.Listing).Count > 0)
            item.Expanded = true;
        if (selected && _removed == item) ClearFeedback();
        _draft.EnsurePrimary();
        await MarkEdited();
    }

    // Once Create has pointed out problems, each correction removes its own message.
    private void Recheck()
    {
        if (_issues.Count > 0)
            _issues = AssetAddValidator.Validate(_draft, Catalog);
    }

    private AssetFieldIssues IssuesFor(Guid? listing) =>
        new(listing is Guid key ? $"{_fieldPrefix}-{key:N}" : _fieldPrefix, _issues.Where(x => x.ListingKey == listing));

    private async Task ReplaceDraft(AssetAddDraft draft)
    {
        _draft = draft;
        foreach (var item in _draft.SelectedListings)
            item.Expanded = AssetAddValidator.MissingListingFields(item.Listing).Count > 0;
        ClearFeedback();
        _issues = [];
        _saveState = AssetAddSaveState.Idle;
        _submitted = null;
        _step = AssetAddStep.Review;
        await ResetDirty();
    }

    // Back to the same search results.
    private async Task CancelReviewAsync()
    {
        if (!await CanReplaceDraftAsync()) return;
        ClearFeedback();
        _issues = [];
        _step = AssetAddStep.Search;
        await ResetDirty();
    }

    private async Task MarkEdited()
    {
        Recheck();
        if (_dirty) return;
        _dirty = true;
        await DirtyChanged.InvokeAsync(true);
    }

    private async Task ResetDirty()
    {
        if (!_dirty) return;
        _dirty = false;
        await DirtyChanged.InvokeAsync(false);
    }

    private async Task ListingEdited(AssetAddListing item)
    {
        // Any change to the listing's identity makes the last price-source lookup or pick stale.
        if (item.SymbolIdentity is not null && item.SymbolIdentity != AssetAddNormalizer.ListingIdentity(item.Listing))
            item.ClearSymbols();
        await MarkEdited();
    }

    private void ToggleEdit(AssetAddListing item) => item.Expanded = !item.Expanded;

    private async Task AddListing()
    {
        var item = new AssetAddListing(new AssetListingDto { IsActive = true, PriceMultiplier = 1m }) { Selected = true, Expanded = true };
        _draft.Listings.Add(item);
        _draft.EnsurePrimary();
        await MarkEdited();
    }

    // Removing keeps the listing object so Undo restores it as it was; the last selected listing cannot be removed.
    private async Task RemoveListing(AssetAddListing item)
    {
        if (_draft.SelectedListings.Count() <= 1) return;
        item.Selected = false;
        item.Expanded = false;
        _draft.EnsurePrimary();
        await MarkEdited();
        if (_isDisposed) return;
        ClearFeedback();
        _removed = item;
        _feedback = Messages.Show($"Removed {item.Label}.", () => OnPageAsync(async () =>
        {
            item.Selected = true;
            _draft.EnsurePrimary();
            ClearFeedback();
            await MarkEdited();
            if (!_isDisposed) Messages.Show($"{item.Label} is back.");
        }));
    }

    private async Task FindSymbols(AssetAddListing item)
    {
        item.SymbolError = null;
        if (AssetAddValidator.MissingListingFields(item.Listing).Count > 0)
        {
            item.SymbolError = "Enter the ticker, exchange code, exchange name and currency first.";
            return;
        }

        var identity = AssetAddNormalizer.ListingIdentity(item.Listing);
        await Run(async () =>
        {
            var results = await Client.FindExternalSymbols(ToInstrument(item), null, _lifetime.Token);
            // The listing was edited while the lookup ran: its answer no longer applies.
            if (identity != AssetAddNormalizer.ListingIdentity(item.Listing)) return;
            item.Suggestions.Clear();
            item.Suggestions.AddRange(results);
            item.SymbolIdentity = identity;
            if (!results.Any(x => x.Status == "resolved" && x.Symbol is not null))
                item.SymbolError = "No provider found this symbol. Check the ticker and venue, then find it again.";
        }, () => FindSymbols(item));
    }

    private async Task UseSuggestion(AssetAddListing item, MarketDataSymbolResolution suggestion)
    {
        item.Listing.MarketDataSymbols.Clear();
        item.Listing.MarketDataSymbols.Add(new MarketDataSymbolDto
        {
            Provider = suggestion.Provider,
            Symbol = suggestion.Symbol ?? string.Empty,
            ProviderExchangeCode = suggestion.ExchangeCode,
            Currency = suggestion.Currency ?? item.Listing.TradingCurrency,
            IsPrimary = true,
            IsEnabled = true
        });
        item.Suggestions.Clear();
        item.SymbolError = null;
        item.SymbolIdentity = AssetAddNormalizer.ListingIdentity(item.Listing);
        await MarkEdited();
    }

    private async Task RemoveSource(AssetAddListing item)
    {
        var sources = item.Listing.MarketDataSymbols.ToArray();
        var identity = AssetAddNormalizer.ListingIdentity(item.Listing);
        var sourceIdentity = item.SymbolIdentity;
        item.ClearSymbols();
        await MarkEdited();
        if (_isDisposed) return;

        ClearFeedback();
        _feedback = Messages.Show("Price source removed.", () => OnPageAsync(async () =>
        {
            if (item.HasSource || identity != AssetAddNormalizer.ListingIdentity(item.Listing))
                return;
            item.Listing.MarketDataSymbols.AddRange(sources);
            item.SymbolIdentity = sourceIdentity;
            await MarkEdited();
            if (!_isDisposed) Messages.Show("Price source restored.");
        }));
    }

    private InstrumentDiscoveryResultDto ToInstrument(AssetAddListing item) => new()
    {
        Source = "Manual",
        DisplayName = _draft.Details.Name.Trim().Length > 0 ? _draft.Details.Name.Trim() : item.Listing.Ticker,
        SecurityType = _draft.Details.Type.ToString(),
        Ticker = item.Listing.Ticker.Trim(),
        ExchangeMic = AssetAddNormalizer.Text(item.Listing.ExchangeMic),
        ExchangeName = AssetAddNormalizer.Text(item.Listing.ExchangeName),
        TradingCurrency = AssetAddNormalizer.Currency(item.Listing.TradingCurrency),
        ListingFigi = AssetAddNormalizer.Identifier(item.Listing.ListingFigi),
        Isin = AssetAddNormalizer.Identifier(_draft.Details.Isin),
        ShareClassFigi = AssetAddNormalizer.Identifier(_draft.Details.ShareClassFigi),
        CompositeFigi = AssetAddNormalizer.Identifier(_draft.Details.CompositeFigi)
    };

    private async Task Create()
    {
        ClearFeedback();
        _issues = AssetAddValidator.Validate(_draft, Catalog);
        if (_issues.Count > 0)
        {
            // Open every listing with a problem so its message is visible; the values stay exactly as typed.
            foreach (var listing in _draft.Listings.Where(x => _issues.Any(issue => issue.ListingKey == x.Key)))
                listing.Expanded = true;
            return;
        }

        _submitted = _draft.ToDto();
        await Run(async () =>
        {
            if (!await Messages.SendDeletesAsync()) return;
            _catalogIdsAtSubmit = (await Client.GetAssets(_lifetime.Token)).Select(x => x.Id).ToHashSet();
            await BusyChanged.InvokeAsync(true);
            // Once the page has replaced this card with the new asset, busy is about that one.
            try { await Submit(); }
            finally { if (!_isDisposed) await BusyChanged.InvokeAsync(false); }
        }, Create);
    }

    private async Task Submit()
    {
        _saveState = AssetAddSaveState.Saving;
        StateHasChanged();
        try
        {
            var created = await Client.CreateExternalAsset(_submitted!, _lifetime.Token);
            if (AssetAddGraph.Matches(_submitted!, created))
                await Completed(created);
            else
                await Confirm();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (AssetRequestRejectedException ex)
        {
            ShowError($"{ex.Message} Your entries are kept.", Create);
            _saveState = AssetAddSaveState.NotSaved;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Asset create did not return a confirmed result; checking the catalog.");
            await Confirm();
        }
    }

    private async Task ConfirmAgain()
    {
        ClearFeedback();
        await BusyChanged.InvokeAsync(true);
        try { await Confirm(); }
        finally { if (!_isDisposed) await BusyChanged.InvokeAsync(false); }
    }

    private async Task Confirm()
    {
        if (_submitted is not AssetDto submitted) return;
        _saveState = AssetAddSaveState.Checking;
        StateHasChanged();
        try
        {
            var catalog = await Client.GetAssets(_lifetime.Token);
            // Only assets that were not in the catalog when the create was sent can be the new one.
            var candidates = catalog
                .Where(x => !_catalogIdsAtSubmit.Contains(x.Id) && IsLikely(x, submitted))
                .ToList();

            List<AssetDto> matches = [];
            var unknown = false;
            foreach (var candidate in candidates)
            {
                var saved = await Client.GetAsset(candidate.Id, _lifetime.Token);
                if (saved is null) unknown = true;
                else if (AssetAddGraph.Matches(submitted, saved)) matches.Add(saved);
            }

            if (matches.Count == 1 && !unknown)
            {
                await Completed(matches[0]);
                return;
            }

            MarkUnconfirmed();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not read the catalog to confirm an asset create.");
            MarkUnconfirmed();
        }
    }

    private void MarkUnconfirmed()
    {
        _saveState = AssetAddSaveState.Unconfirmed;
        ShowError("We couldn't confirm whether the asset was saved. Check again before creating another one.", ConfirmAgain);
    }

    private static bool IsLikely(AssetDto candidate, AssetDto submitted) =>
        string.Equals(candidate.Name.Trim(), submitted.Name.Trim(), StringComparison.OrdinalIgnoreCase)
        || submitted.Isin is not null && string.Equals(candidate.Isin, submitted.Isin, StringComparison.OrdinalIgnoreCase)
        || submitted.ShareClassFigi is not null && string.Equals(candidate.ShareClassFigi, submitted.ShareClassFigi, StringComparison.OrdinalIgnoreCase);

    private async Task Completed(AssetDto created)
    {
        _saveState = AssetAddSaveState.Idle;
        _submitted = null;
        _issues = [];
        ClearFeedback();
        await ResetDirty();
        await OnCreated.InvokeAsync(created);
    }

    private void ReviewAgain()
    {
        ClearFeedback();
        _saveState = AssetAddSaveState.Idle;
        _submitted = null;
    }

    private AssetDto? ExistingAsset() => AssetAddCatalog.FindExisting(_draft.Details.Isin, _draft.Details.ShareClassFigi, Catalog);

    private static string ListingStatus(AssetAddListing item)
    {
        var missing = AssetAddValidator.MissingListingFields(item.Listing);
        if (missing.Count > 0) return missing.Contains("exchange code") || missing.Contains("exchange name")
            ? "Missing exchange" : $"Missing {string.Join(", ", missing)}";
        if (!item.HasSource) return "No price source";
        var symbol = item.Listing.MarketDataSymbols[0];
        return $"{symbol.Provider} {symbol.Symbol}";
    }

    // The retry starts from the press, not from the action: the user may have changed the fields since.
    private async Task Run(Func<Task> action, Func<Task> retry)
    {
        if (_busy) return;
        _busy = true;
        ClearFeedback();
        StateHasChanged();
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Only an answer from the server is worth showing as it is; a lost connection has no useful text of its own.
            var message = ex is AssetRequestRejectedException ? ex.Message : "Couldn’t complete the request.";
            ShowError(message, retry);
            Logger.LogWarning(ex, "An add-asset request failed.");
        }
        finally
        {
            _busy = false;
        }
    }

    private void ShowError(string text, Func<Task> retry)
    {
        if (!_isDisposed) _feedback = Messages.ShowError(text, () => OnPageAsync(retry));
    }

    private Task OnPageAsync(Func<Task> action) => InvokeAsync(async () =>
    {
        if (_isDisposed) return;
        await action();
        if (!_isDisposed) StateHasChanged();
    });

    private void ClearFeedback()
    {
        _removed = null;
        if (_feedback is not { } feedback) return;
        _feedback = null;
        Messages.Close(feedback);
    }

    public void Dispose()
    {
        _isDisposed = true;
        ClearFeedback();
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}