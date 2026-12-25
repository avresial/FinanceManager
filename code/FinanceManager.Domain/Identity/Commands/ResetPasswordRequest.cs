using FinanceManager.Domain.Identity.Validation;
using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Domain.Identity.Commands;

public record ResetPasswordRequest(
    [Required, StringLength(512)] string Token,
    [Required, StringLength(NewPasswordRule.MaximumLength, MinimumLength = NewPasswordRule.MinimumLength)] string NewPassword);