using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Runtime.CompilerServices;

namespace FinanceManager.Infrastructure.Features.Currencies.Repositories;

public class CurrencyRepository(AppDbContext context) : ICurrencyRepository
{
    // Only successful lookups are stable for these add-only rows. A list or a miss can
    // become stale as soon as another scope commits a currency.
    private readonly Dictionary<string, int> _idsByCode = new(StringComparer.Ordinal);

    private bool CanCache => context.Database.CurrentTransaction is null && System.Transactions.Transaction.Current is null;

    public async IAsyncEnumerable<Currency> GetCurrencies([EnumeratorCancellation] CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await EnsureDefaults(ct);

        // Release the reader before the caller can insert a currency during enumeration.
        foreach (var currency in await context.Currencies.ToListAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            yield return currency;
        }
    }

    public async Task<Currency?> GetCurrency(int id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var currency = await context.Currencies.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (currency is not null) return currency;

        await EnsureDefaults(ct);
        return await context.Currencies.FirstOrDefaultAsync(x => x.Id == id, ct);
    }

    public async Task<Currency?> GetByCode(string shortName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalized = shortName.Trim().ToUpperInvariant();
        // FindAsync also reloads the entity if a write conflict cleared the change tracker.
        if (CanCache && _idsByCode.TryGetValue(normalized, out var id))
            return await context.Currencies.FindAsync([id], ct);

        var currency = await context.Currencies.FirstOrDefaultAsync(x => x.ShortName == normalized, ct);
        if (currency is null)
        {
            await EnsureDefaults(ct);
            currency = await context.Currencies.FirstOrDefaultAsync(x => x.ShortName == normalized, ct);
        }

        // Cache the exact query key that the database matched under its collation.
        if (currency is not null && CanCache) _idsByCode[normalized] = currency.Id;
        return currency;
    }

    public async Task<Currency> GetOrAdd(string shortName, string? symbol, CancellationToken ct = default)
    {
        var existing = await GetByCode(shortName, ct);
        if (existing is not null) return existing;

        var normalized = shortName.Trim().ToUpperInvariant();
        var nextId = await GetNextId(ct);
        var currency = new Currency(nextId, normalized, string.IsNullOrWhiteSpace(symbol) ? normalized : symbol);
        context.Currencies.Add(currency);
        await context.SaveChangesAsync(ct);
        if (CanCache) _idsByCode[normalized] = currency.Id;
        return currency;
    }

    private async Task EnsureDefaults(CancellationToken ct)
    {
        var existingCodes = await context.Currencies
            .Select(x => x.ShortName)
            .ToListAsync(ct);

        var missingDefaults = new[] { DefaultCurrency.PLN, DefaultCurrency.USD }
            .Where(x => !existingCodes.Contains(x.ShortName, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var missingCommon = DefaultCurrency.CommonCurrencies
            .Where(x => !existingCodes.Contains(x.ShortName, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (missingDefaults.Count == 0 && missingCommon.Count == 0) return;

        context.Currencies.AddRange(missingDefaults);

        // Common currencies get ids after every already-stored currency, so they never collide
        // with ids handed out earlier by GetOrAdd.
        var nextId = Math.Max(await context.Currencies.MaxAsync(x => (int?)x.Id, ct) ?? 1, 1) + 1;
        foreach (var (shortName, symbol) in missingCommon)
            context.Currencies.Add(new Currency(nextId++, shortName, symbol));

        await context.SaveChangesAsync(ct);
    }

    private async Task<int> GetNextId(CancellationToken ct)
    {
        var maxId = await context.Currencies.MaxAsync(x => (int?)x.Id, ct) ?? 1;
        return maxId + 1;
    }
}