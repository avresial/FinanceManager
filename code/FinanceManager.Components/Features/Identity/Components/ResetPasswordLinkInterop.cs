using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.Identity.Components;

/// <summary>
/// Reads the reset token from the URL fragment (<c>/reset-password#token=…</c>). A fragment never reaches the server,
/// a referrer or a log, unlike a query string. The browser-side function also removes it from the address bar.
/// </summary>
public sealed class ResetPasswordLinkInterop(IJSRuntime js) : IAsyncDisposable
{
    internal const string _modulePath = "./_content/FinanceManager.Components/Features/Identity/Components/ResetPasswordComponent.razor.js";
    internal const string _takeTokenMethod = "takeTokenFromFragment";

    private IJSObjectReference? _module;

    public async Task<string?> TakeTokenAsync()
    {
        _module ??= await js.InvokeAsync<IJSObjectReference>("import", _modulePath);
        return await _module.InvokeAsync<string?>(_takeTokenMethod);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_module is not null)
                await _module.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
    }
}