using FinanceManager.Components.Features.Identity.HttpClients;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Identity.Components;

public partial class ResetPasswordComponent
{
    private string? _error;
    private bool _resetComplete;

    [Parameter] public string? Token { get; set; }

    [Inject] public required ILogger<ResetPasswordComponent> Logger { get; set; }
    [Inject] public required PasswordResetHttpClient PasswordResetHttpClient { get; set; }

    private static Dictionary<string, string> Validate(IReadOnlyDictionary<string, string> fields) => AuthValidation.Collect(
        ("password", AuthValidation.NewPassword(fields["password"])),
        ("confirmation", AuthValidation.Confirmation(fields["confirmation"], fields["password"])));

    private async Task Reset(Dictionary<string, string> fields)
    {
        if (string.IsNullOrWhiteSpace(Token)) return;

        _error = null;
        try
        {
            _resetComplete = await PasswordResetHttpClient.ResetPassword(Token, fields["password"]);
            if (!_resetComplete)
                _error = "This password reset link is invalid or has expired. Please request a new one.";
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error resetting password.");
            _error = "Something went wrong. Please try again.";
        }
    }
}