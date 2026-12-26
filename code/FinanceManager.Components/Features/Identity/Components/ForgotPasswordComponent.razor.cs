using FinanceManager.Components.Features.Identity.HttpClients;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Identity.Components;

public partial class ForgotPasswordComponent
{
    private string? _error;
    private bool _requestSent;
    private string _message = string.Empty;

    [Inject] public required ILogger<ForgotPasswordComponent> Logger { get; set; }
    [Inject] public required PasswordResetHttpClient PasswordResetHttpClient { get; set; }

    private static Dictionary<string, string> Validate(IReadOnlyDictionary<string, string> fields) =>
        AuthValidation.Collect(("username", AuthValidation.Email(fields["username"])));

    private async Task RequestReset(Dictionary<string, string> fields)
    {
        _error = null;
        try
        {
            var response = await PasswordResetHttpClient.ForgotPassword(fields["username"]);

            // The API always answers with the same enumeration-safe message; treat a null (transport failure) as a
            // generic error rather than leaking anything about the account.
            if (response is null)
            {
                _error = "Something went wrong. Please try again.";
                return;
            }

            _message = response.Message;
            _requestSent = true;
        }
        catch (Exception ex)
        {
            // Logged by type only: the request body carries the entered email.
            Logger.LogError("Error requesting password reset ({ExceptionType}).", ex.GetType().Name);
            _error = "Something went wrong. Please try again.";
        }
    }
}