using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Primitives;
using System.Text.Encodings.Web;

namespace FinanceManager.Api.Features.Mcp.OAuth;

internal static class McpOAuthConsentPage
{
    public const string DecisionField = "fm_consent_decision";
    public const string NonceField = "fm_consent_request";

    internal static bool IsDecisionField(string key, string antiforgeryField) =>
        string.Equals(key, DecisionField, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, NonceField, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(key, antiforgeryField, StringComparison.OrdinalIgnoreCase);

    internal static string Render(
        string? appName,
        string userLogin,
        Uri redirectUri,
        bool hasOfflineAccess,
        KeyValuePair<string, StringValues>[] parameters,
        string nonce,
        AntiforgeryTokenSet tokens)
    {
        var name = McpConnections.DisplayName(appName);
        var callbackHost = McpConnections.CallbackHost(redirectUri);
        var inputs = string.Concat(parameters.SelectMany(pair => pair.Value.Select(value => Hidden(pair.Key, value))));
        var refresh = hasOfflineAccess
            ? "<p>The app can renew access after you leave FinanceManager.</p>"
            : string.Empty;

        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <meta name="color-scheme" content="light dark">
                <title>Connect an app · FinanceManager</title>
                <link rel="stylesheet" href="/css/mcp-consent.css">
            </head>
            <body>
                <header>FinanceManager</header>
                <main>
                    <h1>Let this app read your account?</h1>
                    <p class="app-name"><bdi>{{Encode(name)}}</bdi></p>
                    <p>The app supplied this name. You’ll return to <strong><bdi>{{Encode(callbackHost)}}</bdi></strong>.</p>
                    <p>Signed in as <strong><bdi>{{Encode(userLogin)}}</bdi></strong></p>
                    <h2>The app can read</h2>
                    <ul>
                        <li>Cash, bond and investment transactions</li>
                        <li>Investment holdings and values, currencies and financial labels</li>
                        <li>Your user ID, sign-in name and account roles</li>
                    </ul>
                    <p class="read-only">It can’t add, change or delete anything in your account.</p>
                    {{refresh}}
                    <form method="post" action="/connect/authorize">
                        {{inputs}}
                        {{Hidden(tokens.FormFieldName, tokens.RequestToken)}}
                        {{Hidden(NonceField, nonce)}}
                        <button class="allow" type="submit" name="{{DecisionField}}" value="allow">Allow</button>
                        <button type="submit" name="{{DecisionField}}" value="deny">Don't allow</button>
                    </form>
                    <p>To disconnect later, go to <a href="/UserSettings#connected-apps">Connected apps in User settings</a>.</p>
                </main>
            </body>
            </html>
            """;
    }

    private static string Encode(string value) => HtmlEncoder.Default.Encode(value);

    private static string Hidden(string name, string? value) =>
        $"""<input type="hidden" name="{Encode(name)}" value="{Encode(value ?? string.Empty)}">""";
}