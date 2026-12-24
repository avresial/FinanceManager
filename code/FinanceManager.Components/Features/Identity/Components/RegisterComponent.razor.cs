using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using System.ComponentModel.DataAnnotations;

namespace FinanceManager.Components.Features.Identity.Components;

public partial class RegisterComponent
{
    private bool _accountCreated;
    private bool _passwordMismatch;
    private int _passwordFieldsVersion;
    private string? _error;

    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required IUserService UserService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }

    private async Task Register(Dictionary<string, string> fields)
    {
        var email = fields["username"];
        var password = fields["password"];
        _accountCreated = false;
        _passwordMismatch = password != fields["confirmation"];
        _error = !new EmailAddressAttribute().IsValid(email) ? "Invalid email address"
            : _passwordMismatch ? "Passwords don't match" : null;
        if (_error is not null) return;

        if (!await UserService.AddUser(email, password, PricingLevel.Free, fields["given-name"], fields["family-name"]))
            _error = "Incorrect username or password.";
        else if ((await LoginService.Login(email, password)).IsSuccess)
            Navigation.NavigateTo("");
        else
            _accountCreated = true;

        _passwordFieldsVersion++;
    }
}