namespace FinanceManager.Domain.Identity.Exceptions;

/// <summary>
/// Thrown when removing or demoting an administrator is refused. The message is the reason, written for the person who
/// asked; the API sends it with a 409 and the HTTP client throws it again so the pages can show it.
/// </summary>
public class AdministratorProtectedException(string reason) : InvalidOperationException(reason);