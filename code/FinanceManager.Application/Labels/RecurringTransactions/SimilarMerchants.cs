using System.Runtime.InteropServices;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Which merchants of one history are the same merchant (<see cref="MerchantSimilarity"/>). Builds the similarity sets up front
/// because the analysis asks about the same names again for almost every transaction.
/// </summary>
internal sealed class SimilarMerchants
{
    private const int _minimumCliqueSize = 32;
    private const int _candidatePrefixLength = 8;

    private readonly Dictionary<string, string> _keys = [];
    private readonly Dictionary<string, HashSet<string>> _similarKeys = [];
    private readonly Dictionary<IReadOnlySet<string>, string>? _isolatedCliqueKeys;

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
            var groups = Enumerable.Range(0, keys.Length).GroupBy(i =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = keys[i];
                return key[..Math.Min(_candidatePrefixLength, RequiredPrefixLength(key.Length))];
            });

            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (group.Count() < _minimumCliqueSize) continue;

                // This prefix leaves at most the longer name's edit allowance in either suffix.
                // The required prefix length grows monotonically, so it also proves pairs of shorter names.
                var longest = keys[group.MaxBy(i => keys[i].Length)];
                var requiredLength = RequiredPrefixLength(longest.Length);
                if (group.All(i => keys[i].AsSpan().StartsWith(longest.AsSpan(0, requiredLength), StringComparison.Ordinal)))
                {
                    RegisterClique(group);
                    continue;
                }

                // On a failed whole-group proof, each name's full required prefix can still prove smaller groups.
                foreach (var subgroup in group.GroupBy(i => keys[i][..RequiredPrefixLength(keys[i].Length)]))
                    if (subgroup.Count() >= _minimumCliqueSize) RegisterClique(subgroup);
            }

            void RegisterClique(IEnumerable<int> group)
            {
                var clique = group.Select(i => keys[i]).ToArray();
                (cliques ??= []).Add(clique);
                cliqueByIndex ??= new string[]?[keys.Length];
                foreach (var i in group)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    cliqueByIndex[i] = clique;
                }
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
            var isolated = true;
            foreach (var key in clique)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var neighbors = _similarKeys[key];
                // Outside edges belong to individual names, even within a clique.
                if (neighbors.Count == 1) _similarKeys[key] = shared;
                else
                {
                    isolated = false;
                    neighbors.UnionWith(shared);
                }
            }

            // A shared lookup bucket is safe only when every key in the group has this same neighborhood.
            if (isolated) (_isolatedCliqueKeys ??= new(ReferenceEqualityComparer.Instance)).Add(shared, clique[0]);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static int RequiredPrefixLength(int length) => length - (int)(length * (1.0 - MerchantSimilarity.Threshold));

    /// <summary>The normalised name.</summary>
    public string KeyOf(string merchant) => _keys[merchant];

    /// <summary>The normalised names of the same merchant, its own included.</summary>
    public IReadOnlySet<string> KeysSimilarTo(string merchant) => _similarKeys[_keys[merchant]];

    public string? SharedBucketKey(IReadOnlySet<string> neighbors) => _isolatedCliqueKeys?.GetValueOrDefault(neighbors);

    public string OrderedBucketKeyOf(string merchant)
    {
        var key = KeyOf(merchant);
        return _isolatedCliqueKeys is null ? key : SharedBucketKey(_similarKeys[key]) ?? key;
    }

    public bool AreSame(string a, string b) => _similarKeys[_keys[a]].Contains(_keys[b]);
}