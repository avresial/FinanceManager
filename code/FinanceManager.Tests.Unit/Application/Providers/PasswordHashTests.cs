using FinanceManager.Application.Identity;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace FinanceManager.Tests.Unit.Application.Providers;

public class PasswordHashTests
{
    [Fact]
    public void NewHashesHaveIndependentSaltsAndDistinguishUnicode()
    {
        const string password = "żółte-hasło-🔑";
        var first = PasswordHash.Create(password);
        var second = PasswordHash.Create(password);

        Assert.True(first != second);
        Assert.True(PasswordHash.Verify(password, first, out var needsUpgrade));
        Assert.False(needsUpgrade);
        Assert.True(PasswordHash.Verify(password, second));
        Assert.False(PasswordHash.Verify("zółte-hasło-🔑", first));
    }

    [Fact]
    public void LegacyHashUsesOriginalAsciiFallbackAndRequestsUpgrade()
    {
        const string password = "example-ż-hasło";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("example-?-has?o")));

        Assert.True(PasswordHash.Verify(password, hash, out var needsUpgrade));
        Assert.True(needsUpgrade);
        Assert.False(PasswordHash.Verify("incorrect", hash, out needsUpgrade));
        Assert.False(needsUpgrade);
    }

    [Fact]
    public void StoredWorkFactorCanBeVerifiedAndRaised()
    {
        const string password = "invented-password";
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1_000, HashAlgorithmName.SHA256, 32);
        var hash = $"pbkdf2-sha256-v1$1000${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";

        Assert.True(PasswordHash.Verify(password, hash, out var needsUpgrade));
        Assert.True(needsUpgrade);
    }

    [Fact]
    public void UnknownAndMalformedHashesCannotAuthenticate()
    {
        Assert.False(PasswordHash.Verify("invented-password", null));
        Assert.False(PasswordHash.Verify("invented-password", "pbkdf2-sha256-v1$2147483647$abc$abc"));
    }
}