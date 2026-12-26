using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FinanceManager.Application.Identity;

public static class PasswordHash
{
    private const string _version = "pbkdf2-sha256-v1";
    private const int _iterations = 600_000;
    private const int _maximumIterations = 2_000_000;
    private const int _saltSize = 16;
    private const int _keySize = 32;
    private static readonly byte[] _dummySalt = RandomNumberGenerator.GetBytes(_saltSize);

    public static string Create(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(_saltSize);
        var key = Derive(password, salt, _iterations);
        return FormattableString.Invariant($"{_version}${_iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}");
    }

    public static bool Verify(string password, string? storedHash) => Verify(password, storedHash, out _);

    public static bool Verify(string password, string? storedHash, out bool needsUpgrade)
    {
        needsUpgrade = false;

        if (storedHash is { Length: 64 } && storedHash.All(Uri.IsHexDigit))
        {
            // Preserve the original ASCII fallback and uppercase hex format until the user signs in.
            var legacy = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(password)));
            needsUpgrade = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(legacy), Encoding.ASCII.GetBytes(storedHash));
            if (!needsUpgrade)
                _ = Derive(password, _dummySalt, _iterations);
            return needsUpgrade;
        }

        var fields = storedHash?.Split('$', 4);
        Span<byte> salt = stackalloc byte[_saltSize];
        Span<byte> expected = stackalloc byte[_keySize];
        if (fields is not [_version, var cost, var saltText, var keyText] ||
            !int.TryParse(cost, NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) ||
            iterations is <= 0 or > _maximumIterations ||
            !Convert.TryFromBase64String(saltText, salt, out var saltBytes) || saltBytes != _saltSize ||
            !Convert.TryFromBase64String(keyText, expected, out var keyBytes) || keyBytes != _keySize)
        {
            // Unknown users and unusable hashes take the same expensive path as an ordinary failed login.
            _ = Derive(password, _dummySalt, _iterations);
            return false;
        }

        var matches = CryptographicOperations.FixedTimeEquals(Derive(password, salt, iterations), expected);
        needsUpgrade = matches && iterations < _iterations;
        return matches;
    }

    private static byte[] Derive(string password, ReadOnlySpan<byte> salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, _keySize);
}