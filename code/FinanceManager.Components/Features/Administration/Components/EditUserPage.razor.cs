using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class EditUserPage : ComponentBase
{
    private bool _isChangingPassword;
    private readonly List<string> _errors = [];
    private readonly List<string> _warnings = [];
    private readonly List<string> _info = [];

    private Domain.Identity.Entities.User? _userData;

    private bool _isLoadingPage;
    private bool _success;
    private bool _isAdmin;
    private string? _password;
    private string? _confirmPassword;
    private MudForm? _passwordForm;
    private MudTextField<string>? _passwordField;

    [Parameter] public required int UserId { get; set; }

    [Inject] public required IUserService UserService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ILogger<EditUserPage> Logger { get; set; }

    protected override async Task OnParametersSetAsync()
    {
        _isLoadingPage = true;
        _userData = null;
        _errors.Clear();
        _warnings.Clear();
        _info.Clear();

        try
        {
            _userData = await UserService.GetUser(UserId);
            _isAdmin = _userData?.UserRole == UserRole.Admin;
        }
        catch (Exception ex)
        {
            _errors.Add("Failed to load user data. Please try again.");
            Logger.LogError(ex, "Failed to load user data");
        }

        _isLoadingPage = false;
    }

    private string PasswordMatch(string arg)
    {
        if (!string.Equals(_password, arg, StringComparison.Ordinal))
            return "Passwords don't match";

        return "";
    }
    private static IEnumerable<string> PasswordStrength(string pw)
    {

        if (string.IsNullOrWhiteSpace(pw))
        {
            yield return "Password is required!";
            yield break;
        }

#if DEBUG

        yield break;
#else
        if (pw.Length < 8)
            yield return "Password must be at least of length 8";
        if (!Regex.IsMatch(pw, @"[A-Z]"))
            yield return "Password must contain at least one capital letter";
        if (!Regex.IsMatch(pw, @"[a-z]"))
            yield return "Password must contain at least one lowercase letter";
        if (!Regex.IsMatch(pw, @"[0-9]"))
            yield return "Password must contain at least one digit";
#endif
    }

    private async Task ChangeUserRole()
    {
        if (_userData is null) return;

        try
        {
            var role = _isAdmin ? UserRole.Admin : UserRole.User;
            var result = await UserService.UpdateRole(_userData.UserId, role);
            if (!result)
                _errors.Insert(0, "Failed to change role.");
            else
            {
                _userData.UserRole = role;
                _info.Insert(0, "Successfully changed roles.");
            }
        }
        catch (AdministratorProtectedException ex)
        {
            _errors.Insert(0, ex.Message);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, ex.Message);
            _errors.Insert(0, "Failed to change role.");
            return;
        }
    }
    private async Task ChangePasswordAsync()
    {
        if (_isChangingPassword) return;
        _isChangingPassword = true;
        try
        {
            if (_userData is null) return;
            if (_passwordForm is null) return;
            if (string.IsNullOrEmpty(_password)) return;
            if (string.IsNullOrEmpty(_confirmPassword)) return;

            await _passwordForm.Validate();
            if (_passwordForm.IsValid)
            {
                if (!string.Equals(_password, _confirmPassword, StringComparison.Ordinal))
                {
                    _warnings.Insert(0, "New passwords do not match.");
                    return;
                }
                else
                {
                    var result = await UserService.UpdatePassword(_userData.UserId, _confirmPassword);
                    if (!result)
                    {
                        _errors.Insert(0, "Failed to change password.");
                        return;
                    }
                    else
                    {
                        _errors.Clear();
                        _info.Insert(0, "Password changed successfully.");

                        // Only clear the inputs on success — a failed validation or update should leave what the
                        // admin typed in place so they can fix it rather than re-enter from scratch.
                        _password = "";
                        _confirmPassword = "";
                        if (_passwordField is not null)
                            await _passwordField.ResetAsync();
                    }
                }
            }
        }
        finally
        {
            _isChangingPassword = false;
        }
    }
}