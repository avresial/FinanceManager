using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace FinanceManager.Api.Features.Identity.Controllers;

[Route("api/[controller]")]
[ApiController]
[AllowAnonymous]
[Tags("Authentication")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PasswordResetController(
    IPasswordResetService passwordResetService,
    PasswordResetEmailWorker worker,
    IOptions<PasswordResetOptions> options,
    IWebHostEnvironment environment,
    ILogger<PasswordResetController> logger) : ControllerBase
{
    private const string _genericMessage =
        "If an account exists for that email, a password reset link has been sent.";

    [HttpGet("availability")]
    public ActionResult<bool> Availability() => IsAvailable();

    [HttpPost("forgot-password")]
    [EnableRateLimiting(RateLimitingServiceCollectionExtension.AnonymousPasswordPolicy)]
    public IActionResult ForgotPassword(ForgotPasswordRequest request)
    {
        if (!IsAvailable()) return StatusCode(StatusCodes.Status503ServiceUnavailable);

        worker.Enqueue(request.Login);
        return Ok(new ForgotPasswordResponse(_genericMessage));
    }

    [HttpPost("reset-password")]
    [EnableRateLimiting(RateLimitingServiceCollectionExtension.AnonymousPasswordPolicy)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        if (!IsAvailable()) return StatusCode(StatusCodes.Status503ServiceUnavailable);

        try
        {
            var succeeded = await passwordResetService.ResetPassword(request.Token, request.NewPassword, cancellationToken);
            return succeeded ? Ok() : BadRequest("This password reset link is invalid or has expired. Please request a new one.");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("A password reset could not be completed.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private bool IsAvailable() => options.Value.IsAvailable(environment.IsDevelopment());
}