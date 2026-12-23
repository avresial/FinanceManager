namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Fuzzy merchant comparison: names are reduced to lower-case letters and digits, then compared by
/// normalised Levenshtein distance (1.0 = identical).
/// </summary>
internal static class MerchantSimilarity
{
    /// <summary>Two merchants at or above this similarity are treated as the same merchant.</summary>
    public const double Threshold = 0.75;

    // Names this short need no array on the heap.
    private const int _maximumStackLength = 256;

    public static string Normalize(string value) =>
        string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    public static bool IsSameMerchant(string a, string b) => AreSameNormalized(Normalize(a), Normalize(b));

    /// <summary>
    /// True when two names that are already normalised reach the <see cref="Threshold"/>. Gives the same answer as
    /// <see cref="Calculate"/>, but stops as soon as the names are known to be too different.
    /// </summary>
    public static bool AreSameNormalized(string a, string b)
    {
        var maximumDistance = (int)(Math.Max(a.Length, b.Length) * (1.0 - Threshold));
        return Math.Abs(a.Length - b.Length) <= maximumDistance
            && LevenshteinDistance(a, b, maximumDistance) <= maximumDistance;
    }

    public static double Calculate(string a, string b)
    {
        a = Normalize(a);
        b = Normalize(b);
        if (string.Equals(a, b, StringComparison.Ordinal)) return 1.0;
        if (a.Length == 0 || b.Length == 0) return 0.0;

        var longest = Math.Max(a.Length, b.Length);
        return 1.0 - (double)LevenshteinDistance(a, b, longest) / longest;
    }

    /// <summary>The distance, or any number above <paramref name="maximum"/> when the distance is above it.</summary>
    private static int LevenshteinDistance(string s, string t, int maximum)
    {
        // One row of the distance table, overwritten by the next one.
        var row = t.Length < _maximumStackLength ? stackalloc int[t.Length + 1] : new int[t.Length + 1];
        for (var j = 0; j < row.Length; j++) row[j] = j;

        for (var i = 1; i <= s.Length; i++)
        {
            var diagonal = row[0];
            var current = row[0] = i;
            var lowest = i;
            for (var j = 1; j < row.Length; j++)
            {
                var above = row[j];
                current = s[i - 1] == t[j - 1] ? diagonal : 1 + Math.Min(above, Math.Min(current, diagonal));
                diagonal = above;
                row[j] = current;
                lowest = Math.Min(lowest, current);
            }

            // No later row holds a number below the lowest of this one.
            if (lowest > maximum) return lowest;
        }

        return row[^1];
    }
}