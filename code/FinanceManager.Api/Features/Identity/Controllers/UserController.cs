using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Api.Shared.Helpers;
using FinanceManager.Application.Identity;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace FinanceManager.Api.Features.Identity.Controllers;

[Route("api/[controller]")]
[ApiController]
[Tags("Users")]
public class UserController(
    IUserRepository userRepository,
    UsersService usersService,
    IUserPlanVerifier userPlanVerifier,
    ICurrencyRepository currencyRepository,
    IAssetListingRepository assetListingRepository,
    IPasswordResetTokenRepository passwords,
    IRefreshTokenService refreshTokenService,
    IOptions<RefreshTokenOptions> refreshOptions,
    ILogger<UserController> logger) : ControllerBase
{

    [AllowAnonymous]
    [HttpPost]
    [Route("Add")]
    [EnableRateLimiting(RateLimitingServiceCollectionExtension.AnonymousPasswordPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Add(AddUser addUserCommand, CancellationToken cancellationToken = default)
    {
        // Logins are case-insensitive emails; store them lowercased so they match the lowercased lookup performed at
        // login (LoginService lowercases the username). Without this, a login with any uppercase letter is stored
        // verbatim but never found at sign-in on case-sensitive providers like PostgreSQL.
        var login = addUserCommand.UserName.ToLowerInvariant();

        var existingUser = await userRepository.GetUser(login);
        if (existingUser is not null) return Conflict();

        var passwordHash = PasswordHash.Create(addUserCommand.Password);
        try
        {
            var result = await userRepository.AddUser(login, passwordHash, PricingLevel.Free, UserRole.User, addUserCommand.FirstName, addUserCommand.LastName);
            return result ? Ok(result) : BadRequest();
        }
        catch (DuplicateLoginException)
        {
            // A concurrent request created the same login between the lookup above and this insert. Surface it as a
            // conflict, not a 500.
            return Conflict();
        }
    }

    [Authorize]
    [HttpGet]
    [Route("Get/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(UserDto))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(int userId, CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAdminOrAuthenticatedUser(User, userId))
            return Forbid();

        var result = await userRepository.GetUser(userId);
        return result is not null ? Ok(result) : NotFound();
    }


    [Authorize(Roles = "Admin, User")]
    [HttpGet]
    [Route("GetRecordCapacity/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(RecordCapacity))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRecordCapacity(int userId, CancellationToken cancellationToken = default)
    {
        // The Settings page shows every user their own storage use; only Admins may read another user's. #923
        if (!ApiAuthenticationHelper.IsAdminOrAuthenticatedUser(User, userId))
            return Forbid();

        var user = await userRepository.GetUser(userId);
        if (user is null) return NotFound();

        return Ok(new RecordCapacity()
        {
            TotalCapacity = PricingProvider.GetMaxAllowedEntries(user.PricingLevel),
            UsedCapacity = await userPlanVerifier.GetUsedRecordsCapacity(userId)
        });
    }

    [Authorize(Roles = "Admin, User")]
    [HttpDelete]
    [Route("Delete/{userId:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(int userId, CancellationToken cancellationToken = default)
    {
        // A "User"-role caller may only delete their own account; Admins may delete anyone.
        if (!ApiAuthenticationHelper.IsAdminOrAuthenticatedUser(User, userId))
            return Forbid();

        try
        {
            return Ok(await usersService.DeleteUser(userId, ApiAuthenticationHelper.GetUserId(User), cancellationToken));
        }
        catch (AdministratorProtectedException ex)
        {
            return Conflict(ex.Message);
        }
    }

    [Authorize(Roles = "Admin, User")]
    [HttpPut]
    [Route("UpdatePassword")]
    [EnableRateLimiting(RateLimitingServiceCollectionExtension.AuthPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdatePassword(UpdatePassword updatePassword, CancellationToken cancellationToken = default)
    {
        // A "User"-role caller may only change their own password and must prove they know the current one.
        // Admins may reset any user's password without supplying the current password.
        if (!ApiAuthenticationHelper.IsAdminOrAuthenticatedUser(User, updatePassword.UserId))
            return Forbid();

        // Changing a password again would renew a session that the last change ended, and an administrator needs no
        // current password for it. The app answers a 401 by refreshing, which only a session that is still valid can do.
        if (SessionIssuedAt.Read(User) is not DateTime issuedAt ||
            await passwords.WasPasswordChangedSince(ApiAuthenticationHelper.GetUserId(User), issuedAt, cancellationToken))
            return Unauthorized();

        Func<string, bool>? verifyCurrentPassword = null;
        if (!ApiAuthenticationHelper.IsAdmin(User))
        {
            var user = await userRepository.GetUser(updatePassword.UserId);
            if (user is null) return NotFound();

            if (string.IsNullOrEmpty(updatePassword.CurrentPassword))
                return BadRequest("Current password is required.");

            verifyCurrentPassword = hash => PasswordHash.Verify(updatePassword.CurrentPassword, hash);
        }

        var passwordHash = PasswordHash.Create(updatePassword.Password);
        if (!await passwords.TryChangePassword(updatePassword.UserId, verifyCurrentPassword, passwordHash, cancellationToken))
            return verifyCurrentPassword is null ? BadRequest() : BadRequest("Current password is incorrect.");

        if (ApiAuthenticationHelper.IsAuthenticatedUser(User, updatePassword.UserId))
            await KeepOwnSession(passwordHash, cancellationToken);

        return Ok(true);
    }

    // A password change ends every session of the account. The browser that made the change gets a new one, so only the
    // others are signed out. The presence cookie only tells whether this browser had a session to keep.
    private async Task KeepOwnSession(string passwordHash, CancellationToken cancellationToken)
    {
        var userId = ApiAuthenticationHelper.GetUserId(User);
        if (userId <= 0 || !Request.Cookies.ContainsKey(RefreshTokenCookie.PresenceCookieName))
            return;

        try
        {
            var refreshToken = await refreshTokenService.IssueForPassword(userId, passwordHash, cancellationToken);
            if (refreshToken is null) return;

            RefreshTokenCookie.Append(Response, Request.IsHttps, refreshOptions.Value.CookieName, refreshToken,
                DateTimeOffset.UtcNow.AddDays(refreshOptions.Value.SlidingValidityDays));
        }
        catch (Exception ex)
        {
            // The password is already changed; without a new session the user signs in again.
            logger.LogError(ex, "Could not renew the session of user {UserId} after a password change", userId);
        }
    }

    [Authorize(Roles = "Admin, User")]
    [HttpPut]
    [Route("UpdatePreferredCurrency")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdatePreferredCurrency(UpdatePreferredCurrency updatePreferredCurrency, CancellationToken cancellationToken = default)
    {
        // A "User"-role caller may only change their own preferred currency; Admins may change anyone's.
        if (!ApiAuthenticationHelper.IsAdminOrAuthenticatedUser(User, updatePreferredCurrency.UserId))
            return Forbid();

        // Only currencies from the predefined list are accepted — the id must exist.
        if (await currencyRepository.GetCurrency(updatePreferredCurrency.CurrencyId, cancellationToken) is null)
            return BadRequest("Unknown currency.");

        var result = await userRepository.UpdatePreferredCurrency(updatePreferredCurrency.UserId, updatePreferredCurrency.CurrencyId);
        return result ? Ok(result) : BadRequest();
    }

    [Authorize(Roles = "Admin, User")]
    [HttpPut]
    [Route("UpdatePreferredBenchmark")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> UpdatePreferredBenchmark(
        UpdatePreferredBenchmark updatePreferredBenchmark,
        CancellationToken cancellationToken = default)
    {
        if (!ApiAuthenticationHelper.IsAdminOrAuthenticatedUser(User, updatePreferredBenchmark.UserId))
            return Forbid();

        if (updatePreferredBenchmark.AssetListingId is long listingId
            && await assetListingRepository.Get(listingId, cancellationToken) is null)
            return BadRequest("Unknown investment benchmark.");

        var result = await userRepository.UpdatePreferredBenchmark(
            updatePreferredBenchmark.UserId,
            updatePreferredBenchmark.AssetListingId);
        return result ? Ok(result) : BadRequest();
    }

    // Keep the former endpoint explicitly forbidden for older clients; tier changes require a gift code.
    [Authorize]
    [HttpPut("UpdatePricingPlan")]
    public IActionResult UpdatePricingPlan(UpdatePricingPlan updatePricingPlan, CancellationToken cancellationToken = default) => Forbid();

    [Authorize(Roles = "Admin")]
    [HttpPut]
    [Route("UpdateUserRole")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(bool))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateUserRole(UpdateUserRole updateUserRole, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(updateUserRole.UserRole)) return BadRequest();

        try
        {
            var result = await usersService.UpdateRole(updateUserRole.UserId, updateUserRole.UserRole, ApiAuthenticationHelper.GetUserId(User), cancellationToken);
            return result ? Ok(result) : NotFound();
        }
        catch (AdministratorProtectedException ex)
        {
            return Conflict(ex.Message);
        }
    }
}