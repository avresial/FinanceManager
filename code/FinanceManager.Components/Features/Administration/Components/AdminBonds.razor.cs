using FinanceManager.Components.Features.Administration.Components.Bonds;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Globalization;
using System.Net;

namespace FinanceManager.Components.Features.Administration.Components;

/// <summary>
/// The list of bonds and, beside or above it, the card of one. The address says what is open (<c>?bond=7</c>, or
/// <c>?bond=new</c>), so Back closes the card. Nothing in the list may move for that.
/// </summary>
public partial class AdminBonds : ComponentBase, IAsyncDisposable
{
    private const string _route = "Admin/Bonds";
    private const string _new = "new";
    // Kept with the history entry of a card that was opened from the list: Back leads to the list.
    private const string _openedFromList = "opened-from-list";

    private readonly SideCardPosition _sideCard = new();
    private ElementReference _root;
    private DotNetObjectReference<AdminBonds>? _self;
    private IJSObjectReference? _script;
    private bool _isAttaching;
    private bool _isDisposed;

    private List<BondDetails>? _bonds;
    private List<BondDetails> _listed = [];
    private bool _hasLoadError;
    private string _search = string.Empty;
    private readonly BondVersions _versions = new();
    private int _limit = BondList.PageSize;

    // What the address says is open.
    private string? _openKey;
    private int? _openId;
    private BondDetails? _shown;
    private BondCard? _card;
    // Every opening gets a card of its own.
    private int _session;
    private bool _isClosing;
    private string? _focusAfterClosing;

    // What the script does once the page shows the change.
    private readonly Queue<(string Function, object?[] Args)> _afterRender = [];

    [SupplyParameterFromQuery(Name = "bond")] public string? Bond { get; set; }

    [Inject] public required BondDetailsHttpClient Bonds { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required IDateTimeProvider Clock { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Inject] public required ILogger<AdminBonds> Logger { get; set; }

    // Bonds are valued by UTC days.
    private DateOnly Today => DateOnly.FromDateTime(Clock.UtcNow);

    protected override Task OnInitializedAsync()
    {
        Messages.Changed += OnMessagesChanged;
        return LoadAsync();
    }

    private void OnMessagesChanged()
    {
        if (_isDisposed) return;
        _ = InvokeAsync(StateHasChanged);
    }

    private async Task LoadAsync()
    {
        _hasLoadError = false;
        try
        {
            Keep(await Bonds.GetAll());
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load the bonds");
            _hasLoadError = true;
            _bonds = null;
            return;
        }

        List();
        Place();
    }

    protected override void OnParametersSet()
    {
        _isClosing = false;
        Place();
    }

    // Shows what the address says.
    private void Place()
    {
        if (Bond == _openKey || Bond is not null && _bonds is null) return;

        var bond = int.TryParse(Bond, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? KnownBonds?.FirstOrDefault(x => x.Id == id) : null;
        if (Bond is not null && Bond != _new && bond is null)
        {
            // A link to a bond that is gone, or to nothing that can be a bond, leads to the list.
            Navigation.NavigateTo(_route, replace: true);
            return;
        }

        var previous = _openKey;
        _openKey = Bond;
        _openId = bond?.Id;
        if (Bond is not null) StartCard(bond);
        else
        {
            AfterRender("placed", false, _focusAfterClosing ?? (previous == _new ? "add" : $"bond-{previous}"));
            _focusAfterClosing = null;
        }

        // Nobody knows whether the last change was made, so the list may be out of date.
        if (_card is { IsUncertain: true }) _ = LoadAgainAsync();
    }

    private async Task LoadAgainAsync()
    {
        if (_isDisposed) return;
        await LoadAsync();
        if (!_isDisposed) StateHasChanged();
    }

    private void StartCard(BondDetails? bond)
    {
        _shown = bond;
        _session++;
        AfterRender("placed", true, null);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_isAttaching && _script is null) return;
        if (!_isAttaching)
        {
            _isAttaching = true;
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/Administration/Components/AdminBonds.razor.js");
            if (module is null || _isDisposed) return;
            _self = DotNetObjectReference.Create(this);
            _script = await module.InvokeAsync<IJSObjectReference>("attach", _root, _self);
            // The page was left while the script attached itself.
            if (_isDisposed) await DetachAsync();
        }

        while (!_isDisposed && _script is not null && _afterRender.TryDequeue(out var call)) await _script.InvokeVoidAsync(call.Function, call.Args);
    }

    private void AfterRender(string function, params object?[] args)
    {
        _afterRender.Enqueue((function, args));
        StateHasChanged();
    }

    // ---- The list

    // Deleted bonds keep their place in both lists, so Undo brings them back to where they were.
    private IReadOnlyList<BondDetails>? KnownBonds => _bonds is null ? null : [.. _bonds.Where(bond => !IsDeleted(bond))];
    private IReadOnlyList<BondDetails> ListedBonds => [.. _listed.Where(bond => !IsDeleted(bond))];

    private bool IsDeleted(BondDetails bond) => Messages.IsDeleted(("admin-bond", bond.Id));

    private void List()
    {
        var text = _search.Trim();
        _listed = [.. (_bonds ?? []).Where(bond => bond.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || bond.Issuer.Contains(text, StringComparison.OrdinalIgnoreCase))];
    }

    // Newest first, where a new bond appears too.
    private void Keep(List<BondDetails> bonds) => _bonds = [.. bonds.OrderByDescending(bond => bond.Id)];

    // The card asks the user to look for a bond in the list, so nothing may hide it.
    private void ShowRead(List<BondDetails> bonds)
    {
        _hasLoadError = false;
        Keep(bonds);
        Find(string.Empty);
    }

    private void Find(string search)
    {
        _search = search;
        _limit = BondList.PageSize;
        List();
    }

    private void ClearSearch()
    {
        Find(string.Empty);
        AfterRender("focus", "search");
    }

    private void ShowMore()
    {
        var firstNew = ListedBonds[_limit];
        _limit += BondList.PageSize;
        AfterRender("focus", $"bond-{firstNew.Id}");
    }

    private void Replace(BondDetails bond)
    {
        // A held delete can end after its card was closed and the same bond opened again.
        _card?.ShowStored(bond);
        if (_bonds?.FindIndex(x => x.Id == bond.Id) is not (>= 0 and int place)) return;
        // Its place stays, also when it no longer matches the search it was found with.
        if (_listed.IndexOf(_bonds[place]) is >= 0 and int listed) _listed[listed] = bond;
        _bonds[place] = bond;
    }

    private void AddCreated(BondDetails bond)
    {
        // The list is missing while it could not be loaded again.
        _bonds?.Insert(0, bond);
        Find(string.Empty);
        // The same card goes on with the bond it has created.
        _openKey = ToKey(bond.Id);
        _openId = bond.Id;
        Navigation.NavigateTo($"{_route}?bond={_openKey}", new NavigationOptions { ReplaceHistoryEntry = true, HistoryEntryState = Navigation.HistoryEntryState });
    }

    private void RemoveMissing(BondDetails bond)
    {
        _focusAfterClosing = FindNeighbour(bond);
        _bonds?.RemoveAll(x => x.Id == bond.Id);
        _listed.RemoveAll(x => x.Id == bond.Id);
    }

    private Task RemoveDeletedAsync(BondDetails bond)
    {
        _focusAfterClosing = FindNeighbour(bond);
        var (client, shown) = (Bonds, bond);
        Messages.Delete(("admin-bond", bond.Id), bond.Name, () => SendDeleteAsync(client, shown, stored => shown = stored));
        return CloseAsync();
    }

    // Trying again after a refusal is based on the bond as it was read then: the message has said that somebody changed it.
    private async Task<string?> SendDeleteAsync(BondDetailsHttpClient client, BondDetails bond, Action<BondDetails> onRefused)
    {
        using CancellationTokenSource patience = new(TimeSpan.FromSeconds(30));
        var result = await client.Delete(bond.Id, _versions.Current(bond.Version), patience.Token);
        if (result.Outcome == BondSaveOutcome.Saved) return null;

        try
        {
            var stored = await client.GetById(bond.Id, patience.Token);
            if (stored is null) return null;
            if (result.Reason is not null) onRefused(stored);
            if (!_isDisposed) await InvokeAsync(() => Replace(stored));
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            Logger.LogWarning(ex, "Could not confirm deletion of bond {BondId}", bond.Id);
            return result.Reason ?? "The server did not confirm the deletion.";
        }
        return result.Reason ?? "The server did not confirm the deletion and the bond still exists.";
    }

    private string FindNeighbour(BondDetails bond)
    {
        var listed = ListedBonds.ToList();
        var place = listed.FindIndex(x => x.Id == bond.Id);
        if (place < 0 || listed.Count == 1) return "add";
        var next = place + 1 < Math.Min(listed.Count, _limit) ? place + 1 : Math.Max(place - 1, 0);
        return next == place ? "add" : $"bond-{listed[next].Id}";
    }

    // ---- Opening and closing

    private static string ToKey(int id) => id.ToString(CultureInfo.InvariantCulture);

    private async Task OpenAsync(string key)
    {
        if (key == _openKey)
        {
            // The same again starts anew.
            if (_card is not { IsBusy: false } card || !await card.MayDiscardAsync() || key != _openKey) return;
            if (card.IsUncertain) await LoadAsync();
            if (key != _openKey) return;
            var bond = _bonds?.Find(bond => bond.Id == _openId);
            if (key == _new || bond is not null) StartCard(bond);
            else await CloseAsync();
            return;
        }

        // One step in the history for the card, however many bonds are looked at.
        Navigation.NavigateTo($"{_route}?bond={key}", new NavigationOptions
        {
            ReplaceHistoryEntry = _openKey is not null,
            HistoryEntryState = _openKey is null ? _openedFromList : Navigation.HistoryEntryState,
        });
    }

    private async Task CloseAsync()
    {
        // Going back takes a moment, and a second step back would leave the page.
        if (_openKey is null || _isClosing || _card is { IsBusy: true }) return;
        _isClosing = true;
        if (Navigation.HistoryEntryState == _openedFromList) await JS.InvokeVoidAsync("history.back");
        else Navigation.NavigateTo(_route, replace: true);
    }

    // Every way out of the card passes here: its own buttons, the list, the menu and Back.
    private async Task OnLeavingAsync(LocationChangingContext context)
    {
        if (_openKey is null || _card is null) return;
        if (!_card.IsBusy && await _card.MayDiscardAsync())
        {
            // Another step back while the question was open replaced this one, so the card stays, with what is typed.
            if (context.CancellationToken.IsCancellationRequested) _card.KeepInput();
            return;
        }

        context.PreventNavigation();
        _isClosing = false;
    }

    /// <summary>Escape goes back one step: from changing to reading, and from there to the list.</summary>
    [JSInvokable]
    public Task OnEscapeAsync() => _openKey is null || _card is null ? Task.CompletedTask : _card.StepBackAsync();

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        Messages.Changed -= OnMessagesChanged;
        await DetachAsync();
        _self?.Dispose();
    }

    private async Task DetachAsync()
    {
        try
        {
            if (_script is not null)
            {
                await _script.InvokeVoidAsync("detach");
                await _script.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The browser is gone, and its listeners with it.
        }
    }
}