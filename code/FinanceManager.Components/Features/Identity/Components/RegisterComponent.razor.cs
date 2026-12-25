using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Identity.Components;

public partial class RegisterComponent
{
    private bool _accountCreated;
    private int _passwordFieldsVersion;
    private string? _error;

    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required IUserService UserService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }

    private static Dictionary<string, string> Validate(IReadOnlyDictionary<string, string> fields) => AuthValidation.Collect(
        ("username", AuthValidation.Email(fields["username"])),
        ("given-name", AuthValidation.Required(fields["given-name"], "Enter your first name")),
        ("password", AuthValidation.NewPassword(fields["password"])),
        ("confirmation", AuthValidation.Confirmation(fields["confirmation"], fields["password"])));

    private async Task Register(Dictionary<string, string> fields)
    {
        var email = fields["username"];
        var password = fields["password"];
        _accountCreated = false;
        _error = null;

        if (!await UserService.AddUser(email, password, PricingLevel.Free, fields["given-name"], fields["family-name"]))
            _error = "Incorrect username or password.";
        else if ((await LoginService.Login(email, password)).IsSuccess)
            Navigation.NavigateTo("");
        else
            _accountCreated = true;

        _passwordFieldsVersion++;
    }
}