using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Runtime.CompilerServices;

namespace FinanceManager.Infrastructure.Features.Currencies.Repositories;

/// <summary>
/// The tiny Currencies table is re-read for nearly every money-flow request: the rate-card
/// endpoints resolve the display currency through <see cref="GetCurrencies"/>, and each
/// foreign-currency transaction then goes through <see cref="GetOrAdd"/>. The repository keeps a
/// per-scope cache of the rows it has read, so one request pays for the table once instead of
/// once per lookup.
///
/// The cache is safe because currencies are add-only — nothing updates or deletes one — and the
/// only writer is this repository, which updates the cache on insert. Cached values are the
/// context's tracked entities, exactly what the queries returned before, and a new scope (the
/// next request) reads the database again, so no stale view survives a request. Like
/// <see cref="MoneyFlow.Balances.MoneyFlowRateCache"/>, a request sees one consistent snapshot
/// even while another request commits a new currency. The dictionaries are plain because a scope
/// serves one request at a time; <see cref="AppDbContext"/> is not thread-safe either.
/// </summary>
public class CurrencyRepository(AppDbContext context) : ICurrencyRepository
{
    private Dictionary<int, Currency>? _byId;
    private Dictionary<string, Currency>? _byCode;
    private List<Currency>? _all;

    public async IAsyncEnumerable<Currency> GetCurrencies([EnumeratorCancellation] CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var all = _all;
        if (all is null)
        {
            await EnsureDefaults(ct);
            all = await LoadAllAndCache(ct);
        }

        foreach (var currency in all)
        {
            ct.ThrowIfCancellationRequested();
            yield return currency;
        }
    }

    public async Task<Currency?> GetCurrency(int id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_byId?.TryGetValue(id, out var cached) == true) return cached;

        var currency = await context.Currencies.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (currency is not null)
        {
            Cache(currency);
            return currency;
        }

        await EnsureDefaults(ct);
        currency = await context.Currencies.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (currency is not null) Cache(currency);
        return currency;
    }

    public async Task<Currency?> GetByCode(string shortName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalized = shortName.Trim().ToUpperInvariant();
        if (_byCode?.TryGetValue(normalized, out var cached) == true) return cached;

        var currency = await context.Currencies.FirstOrDefaultAsync(x => x.ShortName == normalized, ct);
        if (currency is not null)
        {
            Cache(currency);
            return currency;
        }

        await EnsureDefaults(ct);
        currency = await context.Currencies.FirstOrDefaultAsync(x => x.ShortName == normalized, ct);
        if (currency is not null) Cache(currency);
        return currency;
    }

    public async Task<Currency> GetOrAdd(string shortName, string? symbol, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalized = shortName.Trim().ToUpperInvariant();
        if (_byCode?.TryGetValue(normalized, out var cached) == true) return cached;

        var existing = await context.Currencies.FirstOrDefaultAsync(x => x.ShortName == normalized, ct);
        if (existing is not null)
        {
            Cache(existing);
            return existing;
        }

        await EnsureDefaults(ct);
        existing = await context.Currencies.FirstOrDefaultAsync(x => x.ShortName == normalized, ct);
        if (existing is not null)
        {
            Cache(existing);
            return existing;
        }

        var nextId = await GetNextId(ct);
        var currency = new Currency(nextId, normalized, string.IsNullOrWhiteSpace(symbol) ? normalized : symbol);
        context.Currencies.Add(currency);
        await context.SaveChangesAsync(ct);
        Cache(currency);
        return currency;
    }

    // Keys rows by the code as stored: the lookups compare with ==, which the relational providers
    // resolve per their collation, so a cached hit must mean the same row the query would return.
    private void Cache(Currency currency)
    {
        _byId ??= [];
        _byCode ??= [];
        if (!_byId.ContainsKey(currency.Id)) _byId.Add(currency.Id, currency);
        if (!_byCode.ContainsKey(currency.ShortName)) _byCode.Add(currency.ShortName, currency);
        _all?.Add(currency);
    }

    private async Task<List<Currency>> LoadAllAndCache(CancellationToken ct)
    {
        var loaded = await context.Currencies.ToListAsync(ct);
        var byId = new Dictionary<int, Currency>();
        var byCode = new Dictionary<string, Currency>(StringComparer.Ordinal);
        foreach (var currency in loaded)
        {
            if (!byId.ContainsKey(currency.Id)) byId.Add(currency.Id, currency);
            if (!byCode.ContainsKey(currency.ShortName)) byCode.Add(currency.ShortName, currency);
        }
        _byId = byId;
        _byCode = byCode;
        _all = loaded;
        return loaded;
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