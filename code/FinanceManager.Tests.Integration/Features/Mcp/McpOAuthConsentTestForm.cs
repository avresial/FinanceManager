using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Mcp;

internal static class McpOAuthConsentTestForm
{
    internal static async Task<Dictionary<string, string>> ReadConsentForm(
        HttpClient browser, string url, CancellationToken cancellationToken)
    {
        var response = await browser.GetAsync(url, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Contains("frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        var html = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains("Let this app read your account?", html);
        return Regex.Matches(html, """<input type="hidden" name="([^"]*)" value="([^"]*)">""")
            .ToDictionary(match => WebUtility.HtmlDecode(match.Groups[1].Value),
                match => WebUtility.HtmlDecode(match.Groups[2].Value));
    }

    internal static Task<HttpResponseMessage> SubmitDecision(
        HttpClient browser, Dictionary<string, string> fields, string decision, CancellationToken cancellationToken) =>
        browser.PostAsync("/connect/authorize",
            new FormUrlEncodedContent(new Dictionary<string, string>(fields) { ["fm_consent_decision"] = decision }),
            cancellationToken);
}