using FinanceManager.Domain.Identity.Entities;

namespace FinanceManager.Domain.Identity.Services;

public interface ILoginService
{
    event Action<bool>? LogginStateChanged;
    Task<LoginResult> Login(string username, string password);
    Task<LoginResult> Login(UserSession userSession);

    /// <summary>
    /// Passwordless develop-only login ("guest" or "testuser") through the develop login endpoint. Fails when the
    /// endpoint is unavailable (Production/Release), the login is not supported or no demo session is available.
    /// </summary>
    Task<LoginResult> DevelopLogin(string login);
    Task Logout();

    /// <summary>
    /// Tears down the local session without notifying the server: clears the in-memory user, the bearer header,
    /// browser storage and the cascading authentication state. Used by the 401 handler when a refresh fails — the
    /// access token is already dead, so there is nothing to revoke server-side, but the in-memory state must be
    /// invalidated or the app keeps treating the user as authenticated and loops between the app and the login page.
    /// </summary>
    Task EndSession();
    Task<UserSession?> GetLoggedUser();

    /// <summary>
    /// The access token for a connection that authenticates once and stays open, such as a SignalR hub. Refreshes a
    /// token that has expired or is about to, because no 401 handler does that here. Returns <c>null</c> when signed
    /// out or when the session cannot be refreshed.
    /// </summary>
    Task<string?> GetAccessToken();

    /// <summary>
    /// Attempts to obtain a fresh access token from the refresh-token cookie. Returns <c>true</c> when the session
    /// was restored. Safe to call when not logged in (the server simply returns 401).
    /// </summary>
    Task<bool> TryRefresh();
}