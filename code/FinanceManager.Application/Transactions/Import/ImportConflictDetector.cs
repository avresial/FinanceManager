namespace FinanceManager.Application.Transactions.Import;

// Shared day-level conflict-detection algorithm for account imports. The matching
// algorithm lives here once; each account type keeps its own comparison rules by
// supplying the key selectors (currency keys on date + value, stock additionally on
// ISIN, bond on bond details). The detector returns the raw imported / existing
// entries involved so the calling service can build its own conflict type and reason.
public static class ImportConflictDetector
{
    // Imports paired with existing entries that share the same key. When a key has
    // duplicates on both sides, the first N (= the smaller count) are paired together.
    public static IEnumerable<(TImport Import, TExisting Existing)> GetExactMatches<TImport, TExisting, TKey>(
        IReadOnlyCollection<TImport> imports,
        IReadOnlyCollection<TExisting> existing,
        Func<TImport, TKey> importKey,
        Func<TExisting, TKey> existingKey)
    {
        foreach (var group in imports.GroupBy(importKey))
        {
            var importItems = group.ToList();
            var matchingExisting = existing.Where(e => EqualityComparer<TKey>.Default.Equals(existingKey(e), group.Key)).ToList();
            if (matchingExisting.Count == 0) continue;

            for (int i = 0; i < Math.Min(importItems.Count, matchingExisting.Count); i++)
                yield return (importItems[i], matchingExisting[i]);
        }
    }

    // Imports whose key occurs more often in the import set than in existing entries, paired with
    // how many matching existing entries are already recorded.
    // The surplus is the trailing imports of the group, so each one keeps its own description and contractor.
    public static IEnumerable<(TImport Import, int ExistingMatchCount)> GetImportsMissingFromExisting<TImport, TExisting, TKey>(
        IReadOnlyCollection<TImport> imports,
        IReadOnlyCollection<TExisting> existing,
        Func<TImport, TKey> importKey,
        Func<TExisting, TKey> existingKey)
    {
        foreach (var group in imports.GroupBy(importKey))
        {
            var importItems = group.ToList();
            var matchingExistingCount = existing.Count(e => EqualityComparer<TKey>.Default.Equals(existingKey(e), group.Key));

            for (int i = matchingExistingCount; i < importItems.Count; i++)
                yield return (importItems[i], matchingExistingCount);
        }
    }

    // Pairs each import with a saved row of the same key: rows whose detail (such as the description) is also equal pair
    // first, then the rest pair by position. Whatever stays unpaired is inserted (imports) or deleted (saved rows) when the
    // imported side is kept. The import preview and the save both use this, so the rows a preview flags are the rows a save
    // changes.
    public static (List<(TImport Import, TExisting Existing)> Pairs, List<TImport> UnpairedImports, List<TExisting> UnpairedExisting) Pair<TImport, TExisting, TKey, TDetail>(
        IReadOnlyCollection<TImport> imports,
        IReadOnlyCollection<TExisting> existing,
        Func<TImport, TKey> importKey,
        Func<TExisting, TKey> existingKey,
        Func<TImport, TDetail> importDetail,
        Func<TExisting, TDetail> existingDetail)
        where TKey : notnull
    {
        List<(TImport, TExisting)> pairs = [];
        List<TImport> unpairedImports = [];
        List<TExisting> unpairedExisting = [];
        var existingByKey = existing.GroupBy(existingKey).ToDictionary(g => g.Key, g => g.ToList());
        var importsByKey = imports.GroupBy(importKey).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var (key, keyImports) in importsByKey)
        {
            List<TExisting> remaining = [.. existingByKey.GetValueOrDefault(key) ?? []];
            List<TImport> withoutDetailMatch = [];
            foreach (var import in keyImports)
            {
                var detail = importDetail(import);
                var index = remaining.FindIndex(row => EqualityComparer<TDetail>.Default.Equals(existingDetail(row), detail));
                if (index < 0)
                {
                    withoutDetailMatch.Add(import);
                    continue;
                }
                pairs.Add((import, remaining[index]));
                remaining.RemoveAt(index);
            }

            var byPosition = Math.Min(withoutDetailMatch.Count, remaining.Count);
            for (var i = 0; i < byPosition; i++)
                pairs.Add((withoutDetailMatch[i], remaining[i]));
            unpairedImports.AddRange(withoutDetailMatch.Skip(byPosition));
            unpairedExisting.AddRange(remaining.Skip(byPosition));
        }

        foreach (var (key, keyExisting) in existingByKey)
            if (!importsByKey.ContainsKey(key))
                unpairedExisting.AddRange(keyExisting);

        return (pairs, unpairedImports, unpairedExisting);
    }
}