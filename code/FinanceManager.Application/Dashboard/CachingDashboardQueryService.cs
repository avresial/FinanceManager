using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace FinanceManager.Application.Dashboard;

public class CachingDashboardQueryService(
    DashboardQueryService inner,
    HybridCache cache,
    IServiceScopeFactory scopeFactory,
    IGuestSessionAccessor? guestSessionAccessor = null) : IDashboardQueryService
{
    public async Task<DashboardOverviewDto?> GetOverview(
        int userId, int currencyId, DateTime start, DateTime end,
        CancellationToken cancellationToken = default)
    {
        var key = $"dash:v2:u{userId}:c{currencyId}:{start:O}:{end:O}";
        var fillScopeFactory = scopeFactory;
        var guestUserId = guestSessionAccessor?.GuestUserId;
        var loaded = false;
        var overview = await cache.GetOrCreateAsync<DashboardOverviewDto?>(
            key,
            async ct =>
            {
                // A shared fill can outlive the request that starts it, including its guest claims.
                await using var scope = fillScopeFactory.CreateAsyncScope();
                if (guestUserId is int guestId)
                    scope.ServiceProvider.GetRequiredService<IGuestSessionAccessor>().SetGuestUserId(guestId);

                var query = scope.ServiceProvider.GetRequiredService<DashboardQueryService>();
                var result = await query.GetOverview(userId, currencyId, start, end, ct);
                loaded = true;
                return result;
            },
            options: new HybridCacheEntryOptions { Expiration = TimeSpan.FromMinutes(5) },
            tags: [$"dash:u{userId}", "dash"],
            cancellationToken: cancellationToken);

        // A price-provider refresh can change valuation without a user write/tag invalidation.
        // Cache misses already valued the distribution; hits revalidate only that surface.
        return overview is null || loaded
            ? overview
            : await inner.RefreshAssetsDistribution(overview, cancellationToken);
    }
}