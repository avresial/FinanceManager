using FinanceManager.Components.Features.Identity.Models;
using FinanceManager.Domain.Identity.Commands;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceManager.Components.Features.Identity.HttpClients;

public class PasswordResetHttpClient(HttpClient httpClient)
{
    /// <summary>
    /// Requests a password reset link for the given login. Returns the server's response, whose message is identical
    /// whether or not the account exists.
    /// </summary>
    public async Task<ForgotPasswordResponse?> ForgotPassword(string login)
    {
        var response = await httpClient.PostAsJsonAsync(
            $"{httpClient.BaseAddress}api/PasswordReset/forgot-password", new ForgotPasswordRequest(login));

        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<ForgotPasswordResponse>();
    }

    /// <summary>
    /// Tells whether the server can send reset links, so the sign-in page offers the link only when it works.
    /// Anything other than a JSON <c>true</c> (including a failed request) counts as unavailable.
    /// </summary>
    public async Task<bool> IsForgotPasswordAvailable(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await httpClient.GetAsync(
                $"{httpClient.BaseAddress}api/PasswordReset/availability", cancellationToken);

            if (!response.IsSuccessStatusCode) return false;
            return await response.Content.ReadFromJsonAsync<bool>(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
            // A timeout is a cancellation the caller did not ask for.
            (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    /// <summary>Submits a new password for the given reset token and reports how the server answered.</summary>
    public async Task<PasswordResetOutcome> ResetPassword(string token, string newPassword)
    {
        var response = await httpClient.PostAsJsonAsync(
            $"{httpClient.BaseAddress}api/PasswordReset/reset-password", new ResetPasswordRequest(token, newPassword));

        return response.StatusCode switch
        {
            HttpStatusCode.OK => PasswordResetOutcome.Succeeded,
            HttpStatusCode.BadRequest => PasswordResetOutcome.InvalidOrExpired,
            _ => PasswordResetOutcome.Failed,
        };
    }
}