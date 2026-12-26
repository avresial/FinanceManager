using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.Identity.Components;

public partial class ResetPasswordComponent : IAsyncDisposable
{
    private const string _genericError = "Something went wrong. Please try again.";

    private ResetPasswordLinkInterop? _link;
    private string? _token;
    private bool _tokenRead;
    private bool _resetComplete;
    private bool _linkExpired;
    private string? _error;

    [Inject] public required ILogger<ResetPasswordComponent> Logger { get; set; }
    [Inject] public required PasswordResetHttpClient PasswordResetHttpClient { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }

    private static Dictionary<string, string> Validate(IReadOnlyDictionary<string, string> fields) => AuthValidation.Collect(
        ("password", AuthValidation.NewPassword(fields["password"])),
        ("confirmation", AuthValidation.Confirmation(fields["confirmation"], fields["password"])));

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // The token lives only in the fragment, which prerendering cannot see, so it is read once the page is live.
        if (!firstRender) return;

        _link = new ResetPasswordLinkInterop(JS);
        try
        {
            _token = await _link.TakeTokenAsync();
        }
        catch (JSException)
        {
            // Without the browser the link cannot be read; the page then offers a new link, as for a broken one.
            _token = null;
        }

        _tokenRead = true;
        StateHasChanged();
    }

    private async Task Reset(Dictionary<string, string> fields)
    {
        if (string.IsNullOrWhiteSpace(_token)) return;

        _error = null;
        try
        {
            var outcome = await PasswordResetHttpClient.ResetPassword(_token, fields["password"]);
            switch (outcome)
            {
                case PasswordResetOutcome.Succeeded:
                    _resetComplete = true;
                    break;
                case PasswordResetOutcome.InvalidOrExpired:
                    _linkExpired = true;
                    break;
                default:
                    _error = _genericError;
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Logged by type only: the exception text or the request could carry the token or the new password.
            Logger.LogError("Error resetting password ({ExceptionType}).", ex.GetType().Name);
            _error = _genericError;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_link is not null)
            await _link.DisposeAsync();
    }
}