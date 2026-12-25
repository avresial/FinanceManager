using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Validation;
using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Domain.Identity.Commands;

public record AddUser(
    [Required, EmailAddress, StringLength(256)] string UserName,
    [Required, StringLength(NewPasswordRule.MaximumLength, MinimumLength = NewPasswordRule.MinimumLength)] string Password,
    PricingLevel PricingLevel,
    [StringLength(256)] string? FirstName = null,
    [StringLength(256)] string? LastName = null);