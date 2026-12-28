using System.Runtime.InteropServices;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Which merchants of one history are the same merchant (<see cref="MerchantSimilarity"/>). Builds the similarity sets up front
/// because the analysis asks about the same names again for almost every transaction.
/// </summary>
internal sealed class SimilarMerchants
{
    private readonly Dictionary<string, string> _keys = [];
    private readonly Dictionary<string, HashSet<string>> _similarKeys = [];

    /// <param name="merchants">Every name that will be asked about; repeated names are fine.</param>
    public SimilarMerchants(IEnumerable<string> merchants, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var merchant in merchants)
        {
            ref var key = ref CollectionsMarshal.GetValueRefOrAddDefault(_keys, merchant, out var isKnown);
            if (!isKnown) key = MerchantSimilarity.Normalize(merchant);
        }

        var keys = _keys.Values.Distinct().ToArray();
        foreach (var key in keys) _similarKeys.Add(key, [key]);
        cancellationToken.ThrowIfCancellationRequested();
        if (keys.Length < 2) return;

        string[]?[]? cliqueByIndex = null;
        List<string[]>? cliques = null;
        if (keys.Length >= 256)
        {
            // Equal-length names sharing this prefix need at most the allowed number of suffix substitutions.
            var groups = Enumerable.Range(0, keys.Length).GroupBy(i =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = keys[i];
                var maximumDistance = (int)(key.Length * (1.0 - MerchantSimilarity.Threshold));
                return (key.Length, Prefix: key[..(key.Length - maximumDistance)]);
            });

            foreach (var group in groups)
            {
                if (group.Count() < 32) continue;
                var clique = group.Select(i => keys[i]).ToArray();
                (cliques ??= []).Add(clique);
                cliqueByIndex ??= new string[]?[keys.Length];
                foreach (var i in group) cliqueByIndex[i] = clique;
            }
        }

        var comparer = new MerchantNameComparer(keys);
        for (var i = 0; i < keys.Length - 1; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clique = cliqueByIndex?[i];
            comparer.Select(i);
            if (clique is null)
            {
                for (var j = i + 1; j < keys.Length; j++)
                    if (comparer.IsSameAsSelected(j)) AddPair(i, j);
            }
            else
            {
                for (var j = i + 1; j < keys.Length; j++)
                    if (!ReferenceEquals(clique, cliqueByIndex![j]) && comparer.IsSameAsSelected(j))
                        AddPair(i, j);
            }
        }

        void AddPair(int i, int j)
        {
            _similarKeys[keys[i]].Add(keys[j]);
            _similarKeys[keys[j]].Add(keys[i]);
        }

        if (cliques is null) return;
        foreach (var clique in cliques)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shared = clique.ToHashSet();
            foreach (var key in clique)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var neighbors = _similarKeys[key];
                // Outside edges belong to individual names, even within a clique.
                if (neighbors.Count == 1) _similarKeys[key] = shared;
                else neighbors.UnionWith(shared);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>The normalised name.</summary>
    public string KeyOf(string merchant) => _keys[merchant];

    /// <summary>The normalised names of the same merchant, its own included.</summary>
    public IReadOnlySet<string> KeysSimilarTo(string merchant) => _similarKeys[_keys[merchant]];

    public bool AreSame(string a, string b) => _similarKeys[_keys[a]].Contains(_keys[b]);
}