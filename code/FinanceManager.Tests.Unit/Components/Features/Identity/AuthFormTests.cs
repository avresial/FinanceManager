using Bunit;
using FinanceManager.Components.Features.Identity.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Features.Identity;

[Trait("Category", "Unit")]
public sealed class AuthFormTests : BunitContext
{
    private const string _modulePath = "./_content/FinanceManager.Components/Features/Identity/Components/AuthForm.razor.js";

    [Fact]
    public async Task Submit_UsesBrowserValuesAndFocusesTheRenderedError()
    {
        var fields = new Dictionary<string, string>
        {
            ["username"] = "example@example.invalid",
            ["password"] = "example-password",
        };
        var module = JSInterop.SetupModule(_modulePath);
        module.Setup<Dictionary<string, string>>("readFields", _ => true).SetResult(fields);
        var focus = module.SetupVoid("focusError", _ => true);
        focus.SetVoidResult();

        Dictionary<string, string>? submitted = null;
        var form = Render<AuthForm>(parameters => parameters
            .Add(component => component.SubmitText, "Sign in")
            .Add(component => component.BusyText, "Signing in…")
            .Add(component => component.SubmitId, "login-submit")
            .Add(component => component.ErrorId, "login-error")
            .Add(component => component.Error, "Incorrect username or password.")
            .Add(component => component.OnSubmit, (Dictionary<string, string> values) => submitted = values));

        Assert.Equal("post", form.Find("form").GetAttribute("method"));
        Assert.Equal("submit", form.Find("button").GetAttribute("type"));

        await form.Find("form").SubmitAsync();

        Assert.Equal(fields, submitted);
        Assert.Equal("Incorrect username or password.", form.Find("[role=alert]").TextContent);
        Assert.Single(focus.Invocations);
    }

    [Fact]
    public async Task Submit_WhilePending_ReadsFieldsOnce()
    {
        var module = JSInterop.SetupModule(_modulePath);
        var read = module.Setup<Dictionary<string, string>>("readFields", _ => true);
        var submitCount = 0;
        var form = Render<AuthForm>(parameters => parameters
            .Add(component => component.SubmitText, "Sign in")
            .Add(component => component.BusyText, "Signing in…")
            .Add(component => component.SubmitId, "login-submit")
            .Add(component => component.ErrorId, "login-error")
            .Add(component => component.OnSubmit, (Dictionary<string, string> _) => submitCount++));

        var firstSubmit = form.Find("form").SubmitAsync();
        Assert.True(form.Find("button").HasAttribute("disabled"));
        Assert.Equal("Signing in…", form.Find("button").TextContent.Trim());
        await form.Find("form").SubmitAsync();

        read.SetResult([]);
        await firstSubmit;

        Assert.Equal(1, submitCount);
        Assert.Single(read.Invocations);
        Assert.False(form.Find("button").HasAttribute("disabled"));
    }

    [Fact]
    public async Task FieldError_BlocksSubmit_AndClearsOnTyping()
    {
        var module = JSInterop.SetupModule(_modulePath);
        module.Setup<Dictionary<string, string>>("readFields", _ => true).SetResult(new() { ["username"] = "" });
        module.SetupVoid("focusError", _ => true).SetVoidResult();
        var submitCount = 0;
        var form = Render<AuthForm>(parameters => parameters
            .Add(component => component.SubmitText, "Sign in")
            .Add(component => component.BusyText, "Signing in…")
            .Add(component => component.SubmitId, "login-submit")
            .Add(component => component.ErrorId, "login-error")
            .Add(component => component.Validate, _ => new() { ["username"] = "Enter your email" })
            .Add(component => component.OnSubmit, (Dictionary<string, string> _) => submitCount++)
            .AddChildContent<AuthField>(field => field
                .Add(component => component.Id, "login-email")
                .Add(component => component.Name, "username")
                .Add(component => component.Label, "Email")
                .Add(component => component.Autocomplete, "username")));

        await form.Find("form").SubmitAsync();

        Assert.Equal(0, submitCount);
        Assert.Equal("true", form.Find("input").GetAttribute("aria-invalid"));
        Assert.Equal("Enter your email", form.Find("#login-email-note").TextContent);

        await form.Find("input").InputAsync("e");

        Assert.False(form.Find("input").HasAttribute("aria-invalid"));
        Assert.Empty(form.Find("#login-email-note").TextContent);
    }

    [Fact]
    public async Task Submit_WhenTheScriptCannotLoad_ShowsAMessageInTheForm()
    {
        var js = new Mock<IJSRuntime>();
        js.Setup(runtime => runtime.InvokeAsync<IJSObjectReference>("import", It.IsAny<object?[]?>()))
            .ThrowsAsync(new JSException("offline"));
        Services.AddSingleton(js.Object);
        var form = Render<AuthForm>(parameters => parameters
            .Add(component => component.SubmitText, "Sign in")
            .Add(component => component.BusyText, "Signing in…")
            .Add(component => component.SubmitId, "login-submit")
            .Add(component => component.ErrorId, "login-error"));

        await form.Find("form").SubmitAsync();

        Assert.Equal("Something went wrong. Please try again.", form.Find("[role=alert]").TextContent);
        Assert.False(form.Find("button").HasAttribute("disabled"));
    }
}