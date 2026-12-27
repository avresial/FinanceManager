using FinanceManager.Application.Commands.Login;

namespace FinanceManager.Api.Features.Identity.Guest;

/// <summary>
/// The token of a new demo session, or the refusal. Both are <c>null</c> when the sandbox could not be seeded.
/// </summary>
public sealed record GuestLoginResult(LoginResponseModel? Token, GuestReservation? Refusal = null);