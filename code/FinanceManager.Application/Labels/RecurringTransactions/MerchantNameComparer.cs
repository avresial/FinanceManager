using System.Runtime.Intrinsics;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>Compares normalized names against one selected name at a time.</summary>
internal sealed class MerchantNameComparer
{
    private const int _asciiCount = 128;

    private readonly string[] _keys;
    private readonly Vector256<byte>[] _counts;
    private readonly ulong[] _asciiMasks;
    private readonly Dictionary<(char Character, int Block), ulong> _unicodeMasks = [];
    private readonly ulong[] _positive;
    private readonly ulong[] _negative;
    private int _selected;
    private int _blocks;

    public MerchantNameComparer(string[] keys)
    {
        _keys = keys;
        _counts = new Vector256<byte>[keys.Length];
        var longest = 0;
        Span<byte> counts = stackalloc byte[Vector256<byte>.Count];
        for (var i = 0; i < keys.Length; i++)
        {
            longest = Math.Max(longest, keys[i].Length);
            counts.Clear();
            foreach (var character in keys[i])
            {
                var bucket = character is >= 'a' and <= 'z' ? character - 'a' : 26 + character % 6;
                if (counts[bucket] < byte.MaxValue) counts[bucket]++;
            }
            _counts[i] = Vector256.Create((ReadOnlySpan<byte>)counts);
        }

        // Reuse masks and working vectors across pairs. Only the selected name needs masks.
        var maximumBlocks = BlockCount(longest);
        _asciiMasks = new ulong[maximumBlocks * _asciiCount];
        _positive = new ulong[maximumBlocks];
        _negative = new ulong[maximumBlocks];
    }

    public void Select(int index)
    {
        _asciiMasks.AsSpan(0, _blocks * _asciiCount).Clear();
        _unicodeMasks.Clear();
        _selected = index;
        var key = _keys[index];
        _blocks = BlockCount(key.Length);
        for (var i = 0; i < key.Length; i++)
        {
            var character = key[i];
            var block = i / 64;
            var bit = 1UL << (i % 64);
            if (character < _asciiCount)
                _asciiMasks[block * _asciiCount + character] |= bit;
            else
                _unicodeMasks[(character, block)] = _unicodeMasks.GetValueOrDefault((character, block)) | bit;
        }
    }

    public bool IsSameAsSelected(int index)
    {
        var length = _keys[_selected].Length;
        var other = _keys[index];
        var longest = Math.Max(length, other.Length);
        var maximumDistance = (int)(longest * (1.0 - MerchantSimilarity.Threshold));
        var lengthDifference = Math.Abs(length - other.Length);
        if (lengthDifference > maximumDistance) return false;

        // Every surplus character, and every shortage, needs its own edit. The two differ by the length difference,
        // so the larger of them is (total difference + length difference) / 2. Sharing a bucket or capping a count
        // at 255 can only make that smaller, so a similar pair is never skipped.
        var left = _counts[_selected];
        var right = _counts[index];
        var (low, high) = Vector256.Widen(Vector256.Max(left, right) - Vector256.Min(left, right));
        if ((Vector256.Sum(low + high) + lengthDifference) / 2 > maximumDistance) return false;

        return IsWithin(length, other, maximumDistance);
    }

    private static int BlockCount(int length) => (length + 63) / 64;

    private ulong Mask(char character, int block) => character < _asciiCount
        ? _asciiMasks[block * _asciiCount + character]
        : _unicodeMasks.GetValueOrDefault((character, block));

    // Myers' algorithm keeps the +1 and -1 steps down a column of the Levenshtein table as bits,
    // so one machine word covers 64 characters of the selected name.
    private bool IsWithin(int length, string other, int maximumDistance)
    {
        _positive.AsSpan(0, _blocks).Fill(ulong.MaxValue);
        _negative.AsSpan(0, _blocks).Clear();
        var lastBit = 1UL << ((length - 1) % 64);
        var distance = length;
        var remaining = other.Length;
        foreach (var character in other)
        {
            var change = 1;
            for (var block = 0; block < _blocks; block++)
            {
                // The horizontal step below the last row of one block enters the next block.
                var endBit = block == _blocks - 1 ? lastBit : 1UL << 63;
                change = Advance(Mask(character, block), ref _positive[block], ref _negative[block], endBit, change);
            }
            distance += change;
            // Each remaining character can lower the distance by at most one.
            if (distance - --remaining > maximumDistance) return false;
        }
        return distance <= maximumDistance;
    }

    private static int Advance(ulong matches, ref ulong positive, ref ulong negative, ulong lastBit, int incoming)
    {
        var vertical = matches | negative;
        if (incoming < 0) matches |= 1;
        var horizontal = (unchecked((matches & positive) + positive) ^ positive) | matches;
        var increases = negative | ~(horizontal | positive);
        var decreases = positive & horizontal;
        var outgoing = (increases & lastBit) != 0 ? 1 : (decreases & lastBit) != 0 ? -1 : 0;

        increases <<= 1;
        decreases <<= 1;
        if (incoming > 0) increases |= 1;
        if (incoming < 0) decreases |= 1;
        positive = decreases | ~(vertical | increases);
        negative = increases & vertical;
        return outgoing;
    }
}