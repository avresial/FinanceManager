using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Dashboard.Services;

/// <summary>
/// Holds which page cards the logged-in user has hidden and the order they put the cards in, backed by
/// <see cref="ISnapshotService"/> (browser local storage). Preferences are loaded once per
/// circuit and written through on every change, so <see cref="IsHidden"/> and <see cref="GetOrder"/>
/// can be queried synchronously while the card grid renders.
/// </summary>
public class DashboardCardVisibilityService(
    ISnapshotService snapshotService,
    ILoginService loginService,
    ILogger<DashboardCardVisibilityService> logger)
{
    private readonly Dictionary<string, HashSet<string>> _hiddenByPage = [];
    private readonly Dictionary<string, IReadOnlyList<string>> _orderByPage = [];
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
                GetHiddenCards(page).UnionWith(snapshot.HiddenCardIds);
                _orderByPage[page] = snapshot.CardOrder;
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

    /// <summary>True when no card is hidden and the cards are in their default order.</summary>
    public bool IsDefault(IReadOnlyList<string> defaultIds, string page) =>
        GetHiddenCards(page).Count == 0 && GetOrder(defaultIds, page).SequenceEqual(defaultIds);

    /// <summary>Shows every card of the page again, in the default order.</summary>
    public async Task ResetAsync(string page)
    {
        await EnsureLoadedAsync(page);

        GetHiddenCards(page).Clear();
        _orderByPage.Remove(page);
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

    // Keep the original Dashboard key so existing preferences survive this extraction.
    private async Task<string> GetKeyAsync(string page)
    {
        var user = await loginService.GetLoggedUser();
        return page == "dashboard"
            ? $"dashboard-card-visibility:{user?.UserId ?? 0}"
            : $"dashboard-card-visibility:{page}:{user?.UserId ?? 0}";
    }
}