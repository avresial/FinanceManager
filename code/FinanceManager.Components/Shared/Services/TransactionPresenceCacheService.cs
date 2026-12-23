using Blazored.LocalStorage;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Shared.Services;

/// <summary>Remembers whether the user has any transaction, which decides between the Welcome page and the Dashboard.</summary>
public class TransactionPresenceCacheService(
    ILocalStorageService localStorageService,
    IMemoryCache memoryCache,
    TransactionLogHttpClient transactionLogHttpClient,
    ILoginService loginService,
    ILogger<TransactionPresenceCacheService> logger)
    : LocalStorageStateCacheService<TransactionPresenceSnapshot, UserSession, int>(localStorageService, memoryCache, logger, _cacheKeyPrefix), ITransactionsChangedHandler
{
    // Named after the menu that first used it; kept so entries already in browsers are reused, not left behind.
    private const string _cacheKeyPrefix = "nav-menu-cache-v2";
    private static readonly TimeSpan _maxStale = TimeSpan.FromHours(24);

    public async Task<TransactionPresenceSnapshot?> GetCachedSnapshotAsync(int userId)
        => await GetCachedAsync(userId);

    /// <summary>Drops the entry, so deleting the last transaction brings the Welcome page back.</summary>
    public async Task OnTransactionsChangedAsync()
    {
        try
        {
            if (await loginService.GetLoggedUser() is UserSession user)
                await InvalidateAsync(user.UserId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not invalidate the cached transaction presence.");
        }
    }

    protected override int GetCacheKey(UserSession refreshContext) => refreshContext.UserId;

    protected override async Task<TransactionPresenceSnapshot> BuildStateAsync(UserSession user) => new()
    {
        SchemaVersion = TransactionPresenceSnapshot.CurrentSchemaVersion,
        UserId = user.UserId,
        FetchedAtUtc = DateTime.UtcNow,
        HasTransactions = await transactionLogHttpClient.HasAnyTransactions(user.UserId),
    };

    protected override bool IsUsable(TransactionPresenceSnapshot? snapshot, int cacheKey, DateTime utcNow)
    {
        if (snapshot is null)
            return false;

        if (snapshot.UserId != cacheKey)
            return false;

        if (snapshot.SchemaVersion != TransactionPresenceSnapshot.CurrentSchemaVersion)
            return false;

        return utcNow - snapshot.FetchedAtUtc <= _maxStale;
    }
}