using Blazored.LocalStorage;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Identity.Components;

public partial class LoginComponent
{
    private const string _guestLogin = "Guest";
    private string? _loginError;
    private string? _demoError;
    private bool _isProcessing;
    private bool _isOpeningDemo;
    private bool _forgotPasswordAvailable;
    private bool IsAppSignIn => !string.IsNullOrWhiteSpace(ReturnUrl);

    [Inject] public required ILogger<LoginComponent> Logger { get; set; }
    [Inject] public required IConfiguration Configuration { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ILocalStorageService LocalStorageService { get; set; }
    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required IJSRuntime JSRuntime { get; set; }
    [Inject] public required PasswordResetHttpClient PasswordResetHttpClient { get; set; }

    [Parameter] public string? ReturnUrl { get; set; }

    protected override async Task OnInitializedAsync()
    {
        await NotifyIfSessionExpired();

        bool firstVisit = !(await LocalStorageService.ContainKeyAsync("isThisFirstVisit"));
        if (firstVisit && string.IsNullOrWhiteSpace(ReturnUrl))
        {
            await LocalStorageService.SetItemAsync("isThisFirstVisit", true);
            Navigation.NavigateTo("landingpage");
            return;
        }

        // GetLoggedUser silently restores the session from the refresh-token cookie when one is still valid, so a
        // user returning within the refresh window lands straight back in the app without re-entering credentials.
        var loggedUser = await LoginService.GetLoggedUser();
        if (loggedUser is not null)
        {
            if (await ContinueOAuth(loggedUser))
                return;

            Navigation.NavigateTo("");
        }

        // Asked last so that the redirects above never wait on it. Shown only when the server says it can send links.
        _forgotPasswordAvailable = await PasswordResetHttpClient.IsForgotPasswordAvailable();
    }

    private async Task NotifyIfSessionExpired()
    {
        if (!await LocalStorageService.ContainKeyAsync(TokenRefreshRedirectHandler.SessionExpiredKey))
            return;

        await LocalStorageService.RemoveItemAsync(TokenRefreshRedirectHandler.SessionExpiredKey);
        Snackbar.Add("Your session has expired, please sign in again.", Severity.Info);
    }

    private static Dictionary<string, string> Validate(IReadOnlyDictionary<string, string> fields) => AuthValidation.Collect(
        ("username", AuthValidation.Required(fields["username"], "Enter your email")),
        ("password", AuthValidation.Required(fields["password"], "Enter your password")));

    private async Task Login(Dictionary<string, string> fields)
    {
        if (_isProcessing) return;
        _isProcessing = true;
        _loginError = null;
        _demoError = null;

        try
        {
            var loginResult = await LoginService.Login(fields["username"], fields["password"]);

            if (loginResult.IsSuccess)
            {
                var loggedUser = await LoginService.GetLoggedUser();
                if (loggedUser is null) return;
                if (await ContinueOAuth(loggedUser))
                    return;

                switch (loggedUser.UserRole)
                {
                    case Domain.Identity.Entities.UserRole.User:
                        Navigation.NavigateTo("");
                        break;
                    case Domain.Identity.Entities.UserRole.Admin:
                        Navigation.NavigateTo("Admin/Dashboard");
                        break;
                    default:
                        Navigation.NavigateTo("");
                        break;
                }

                return;
            }

            _loginError = DescribeFailure(loginResult);
        }
        finally
        {
            _isProcessing = false;
        }
    }

    private static string DescribeFailure(LoginResult result) => result.Status switch
    {
        LoginResultStatus.RateLimited => DescribeRateLimit(result.RetryAfter),
        LoginResultStatus.LockedOut => string.IsNullOrWhiteSpace(result.Message)
            ? "This account is temporarily locked due to repeated failed login attempts. Please try again later."
            : result.Message,
        LoginResultStatus.DemoUnavailable => LoginFailureMessages.Demo(result),
        LoginResultStatus.Error => "Something went wrong while signing in. Please try again.",
        _ => "Incorrect username or password.",
    };

    private static string DescribeRateLimit(TimeSpan? retryAfter)
    {
        // Only quote a countdown when the server actually told us how long to wait; otherwise stay generic rather
        // than inventing a "1 second" from a missing/zero Retry-After.
        if (retryAfter is not TimeSpan wait || wait <= TimeSpan.Zero)
            return "Too many attempts. Please wait a moment and try again.";

        var seconds = (int)Math.Ceiling(wait.TotalSeconds);
        return $"Too many attempts. Please try again in {seconds} second{(seconds == 1 ? "" : "s")}.";
    }

    private async Task<bool> ContinueOAuth(UserSession user)
    {
        if (string.IsNullOrWhiteSpace(ReturnUrl) || string.IsNullOrWhiteSpace(user.Token))
            return false;

        await JSRuntime.InvokeVoidAsync("financeManager.postOAuthBridge", user.Token, ReturnUrl);
        return true;
    }

    private async Task LogGuest()
    {
        if (_isProcessing) return;

        _isProcessing = true;
        _isOpeningDemo = true;
        _loginError = null;
        _demoError = null;
        try
        {
            var guestPassword = Configuration["GuestAccount:Password"] ?? "GuestPassword";
            var result = await LoginService.Login(_guestLogin, guestPassword);
            if (result.IsSuccess)
                Navigation.NavigateTo("");
            else
                _demoError = LoginFailureMessages.Demo(result);
        }
        finally
        {
            _isProcessing = false;
            _isOpeningDemo = false;
        }
    }
}