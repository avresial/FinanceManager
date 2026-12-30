using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;
using System.Security.Cryptography;
using System.Text.Json;

namespace FinanceManager.Api.Features.Mcp.OAuth;

public sealed class McpOAuthConsentStore(TimeProvider timeProvider) : IDisposable
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(5);
    private readonly MemoryCache _pending = new(new MemoryCacheOptions { SizeLimit = 4096 });

    public string? Create(int userId, string sessionId, string redirectUri, KeyValuePair<string, StringValues>[] parameters)
    {
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var pending = new PendingConsent(userId, sessionId, redirectUri, Fingerprint(parameters), timeProvider.GetUtcNow() + _lifetime);
        _pending.Set(nonce, pending, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = _lifetime
        });
        return _pending.TryGetValue(nonce, out _) ? nonce : null;
    }

    public bool TryConsume(string nonce, int userId, string sessionId, string redirectUri, KeyValuePair<string, StringValues>[] parameters)
    {
        if (!_pending.TryGetValue<PendingConsent>(nonce, out var pending) ||
            pending is null ||
            pending.UserId != userId ||
            pending.SessionId != sessionId ||
            pending.RedirectUri != redirectUri ||
            pending.ExpiresAt <= timeProvider.GetUtcNow() ||
            !pending.RequestFingerprint.AsSpan().SequenceEqual(Fingerprint(parameters)) ||
            Interlocked.Exchange(ref pending.Consumed, 1) != 0)
        {
            return false;
        }

        _pending.Remove(nonce);
        return true;
    }

    public void Dispose() => _pending.Dispose();

    private static byte[] Fingerprint(KeyValuePair<string, StringValues>[] parameters) =>
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parameters.Select(pair => new { pair.Key, Values = pair.Value.ToArray() })));

    private sealed record PendingConsent(int UserId, string SessionId, string RedirectUri, byte[] RequestFingerprint, DateTimeOffset ExpiresAt)
    {
        public int Consumed;
    }
}