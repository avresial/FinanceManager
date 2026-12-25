using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Dashboard.Services;

/// <summary>
/// Holds which page cards the logged-in user has hidden, the order they put the cards in and the widths they chose, backed by
/// <see cref="ISnapshotService"/> (browser local storage). Preferences are loaded once per
/// circuit and written through on every change, so <see cref="IsHidden"/>, <see cref="GetOrder"/>
/// and <see cref="GetWidth"/> can be queried synchronously while the card grid renders.
/// </summary>
public class DashboardCardVisibilityService(
    ISnapshotService snapshotService,
    ILoginService loginService,
    ILogger<DashboardCardVisibilityService> logger)
{
    private readonly Dictionary<string, HashSet<string>> _hiddenByPage = [];
    private readonly Dictionary<string, IReadOnlyList<string>> _orderByPage = [];
    private readonly Dictionary<string, Dictionary<string, DashboardCardWidth>> _widthsByPage = [];
    private readonly HashSet<string> _loadedPages = [];

    /// <summary>Loads the persisted preferences once per page; safe to call repeatedly.</summary>
    public async Task EnsureLoadedAsync(string page = "dashboard")
    {
        if (_loadedPages.Contains(page))
            return;

        try
        {
            var key = await GetKeyAsync(page);
            var snapshot = await snapshotService.GetAsync<DashboardCardVisibilitySnapshot>(key);
            if (snapshot is not null)
            {
                DashboardCardReplacements.Apply(snapshot);
                GetHiddenCards(page).UnionWith(snapshot.HiddenCardIds);
                _orderByPage[page] = snapshot.CardOrder;
                _widthsByPage[page] = snapshot.CardWidths;
            }
        }
        catch (Exception ex)
        {
            // A failure to read preferences must not break the dashboard; fall back to "all visible".
            logger.LogWarning(ex, "Failed to load dashboard card visibility preferences.");
        }
        finally
        {
            _loadedPages.Add(page);
        }
    }

    /// <summary>True when the user has explicitly hidden the card with <paramref name="cardId"/>.</summary>
    public bool IsHidden(string cardId, string page = "dashboard") => GetHiddenCards(page).Contains(cardId);

    /// <summary>Records and persists whether the card with <paramref name="cardId"/> is hidden.</summary>
    public async Task SetHiddenAsync(string cardId, bool hidden, string page = "dashboard")
    {
        await EnsureLoadedAsync(page);

        var hiddenCards = GetHiddenCards(page);
        var changed = hidden ? hiddenCards.Add(cardId) : hiddenCards.Remove(cardId);
        if (changed)
            await SaveAsync(page);
    }

    /// <summary>All of the page's cards, hidden ones included, in the user's order.</summary>
    public IReadOnlyList<string> GetOrder(IReadOnlyList<string> defaultIds, string page) =>
        DashboardCardOrder.Apply(defaultIds, _orderByPage.GetValueOrDefault(page, []));

    /// <summary>Moves a card to the place of <paramref name="targetId"/> and persists the new order.</summary>
    public async Task MoveAsync(string cardId, string targetId, IReadOnlyList<string> defaultIds, string page)
    {
        await EnsureLoadedAsync(page);

        var order = GetOrder(defaultIds, page);
        var moved = DashboardCardOrder.Move(order, cardId, targetId);
        if (moved.SequenceEqual(order))
            return;

        _orderByPage[page] = moved;
        await SaveAsync(page);
    }

    /// <summary>The width the user chose for the card, or null (Auto) without a choice the card still offers.</summary>
    public DashboardCardWidth? GetWidth(DashboardGridCard card, string page) =>
        GetWidths(page).TryGetValue(card.Id, out var width) && card.Widths.Contains(width) ? width : null;

    /// <summary>Records and persists the width of a card; null puts it back to Auto.</summary>
    public async Task SetWidthAsync(string cardId, DashboardCardWidth? width, string page)
    {
        await EnsureLoadedAsync(page);

        var widths = GetWidths(page);
        if (width is DashboardCardWidth chosen)
        {
            if (widths.TryGetValue(cardId, out var current) && current == chosen)
                return;

            widths[cardId] = chosen;
        }
        else if (!widths.Remove(cardId))
        {
            return;
        }

        await SaveAsync(page);
    }

    /// <summary>True when no card is hidden, the cards are in their default order and every width is Auto.</summary>
    public bool IsDefault(IReadOnlyList<DashboardGridCard> cards, string page)
    {
        string[] defaultIds = [.. cards.Select(card => card.Id)];
        return GetHiddenCards(page).Count == 0
            && GetOrder(defaultIds, page).SequenceEqual(defaultIds)
            && cards.All(card => GetWidth(card, page) is null);
    }

    /// <summary>Shows every card of the page again, in the default order and at automatic widths.</summary>
    public async Task ResetAsync(string page)
    {
        await EnsureLoadedAsync(page);

        GetHiddenCards(page).Clear();
        _orderByPage.Remove(page);
        _widthsByPage.Remove(page);
        await SaveAsync(page);
    }

    private async Task SaveAsync(string page)
    {
        try
        {
            var key = await GetKeyAsync(page);
            await snapshotService.SetAsync(key, new DashboardCardVisibilitySnapshot
            {
                HiddenCardIds = [.. GetHiddenCards(page)],
                CardOrder = [.. _orderByPage.GetValueOrDefault(page, [])],
                CardWidths = new(GetWidths(page)),
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to persist dashboard card visibility preferences.");
        }
    }

    private HashSet<string> GetHiddenCards(string page)
    {
        if (!_hiddenByPage.TryGetValue(page, out var cards))
            _hiddenByPage[page] = cards = [];
        return cards;
    }

    private Dictionary<string, DashboardCardWidth> GetWidths(string page)
    {
        if (!_widthsByPage.TryGetValue(page, out var widths))
            _widthsByPage[page] = widths = [];
        return widths;
    }

    // Keep the original Dashboard key so existing preferences survive this extraction.
    private async Task<string> GetKeyAsync(string page)
    {
        var user = await loginService.GetLoggedUser();
        return page == "dashboard"
            ? $"dashboard-card-visibility:{user?.UserId ?? 0}"
            : $"dashboard-card-visibility:{page}:{user?.UserId ?? 0}";
    }
}