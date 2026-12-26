using System.Net.Http.Headers;
using Xunit;

namespace FinanceManager.Tests.Integration.Shared;

[Trait("Category", "Integration")]
public class SecurityHeadersTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    [Fact]
    public async Task Response_Includes_StandardSecurityHeaders()
    {
        var response = await Client.GetAsync("/alive", TestContext.Current.CancellationToken);

        Assert.True(response.IsSuccessStatusCode);

        Assert.Equal("nosniff", Assert.Single(GetHeader(response, "X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(GetHeader(response, "X-Frame-Options")));
        Assert.Equal("strict-origin-when-cross-origin", Assert.Single(GetHeader(response, "Referrer-Policy")));

        var csp = Assert.Single(GetHeader(response, "Content-Security-Policy"));
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("'wasm-unsafe-eval'", csp);
        // Blazor-ApexCharts evaluates its option/formatter functions as strings, so the dashboard
        // charts require 'unsafe-eval' in script-src (see apexcharts/Blazor-ApexCharts#400).
        Assert.Contains("'unsafe-eval'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    [Fact]
    public async Task ResetPasswordPage_SendsNoReferrer()
    {
        // Served through the fallback to the app shell, which rewrites the request path.
        var response = await Client.GetAsync("/reset-password", TestContext.Current.CancellationToken);

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal("no-referrer", Assert.Single(GetHeader(response, "Referrer-Policy")));
    }

    private static IEnumerable<string> GetHeader(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var responseValues))
            return responseValues;

        if (response.Content.Headers.TryGetValues(name, out var contentValues))
            return contentValues;

        Assert.Fail($"Expected response to contain header '{name}'.");
        return [];
    }
}