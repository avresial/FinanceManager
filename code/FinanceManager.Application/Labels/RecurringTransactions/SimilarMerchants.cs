using System.Runtime.InteropServices;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Which merchants of one history are the same merchant (<see cref="MerchantSimilarity"/>). Every pair of names is compared
/// once, up front, because the analysis asks about the same names again for almost every transaction.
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
        if (keys.Length < 2) return;

        var comparer = new MerchantNameComparer(keys);
        for (var i = 0; i < keys.Length - 1; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            comparer.Select(i);
            for (var j = i + 1; j < keys.Length; j++)
            {
                if (!comparer.IsSameAsSelected(j)) continue;
                _similarKeys[keys[i]].Add(keys[j]);
                _similarKeys[keys[j]].Add(keys[i]);
            }
        }
    }

    /// <summary>The normalised name.</summary>
    public string KeyOf(string merchant) => _keys[merchant];

    /// <summary>The normalised names of the same merchant, its own included.</summary>
    public IReadOnlySet<string> KeysSimilarTo(string merchant) => _similarKeys[_keys[merchant]];

    public bool AreSame(string a, string b) => _similarKeys[_keys[a]].Contains(_keys[b]);
}