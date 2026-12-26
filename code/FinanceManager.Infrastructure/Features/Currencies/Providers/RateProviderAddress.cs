namespace FinanceManager.Infrastructure.Features.Currencies.Providers;

internal static class RateProviderAddress
{
    // Only keyless HTTP endpoints can participate in persistent negative caching.
    public static string CacheSettings(bool enabled, string address) =>
        enabled && Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? uri.AbsoluteUri.TrimEnd('/')
            : string.Empty;
}