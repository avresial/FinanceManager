using Bunit;
using FinanceManager.Components.Shared.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Shared.Components;

public sealed class AppUpdatePromptTests
{
    [Fact]
    public async Task NewVersion_PromptsOnce_AndReloadsOnlyWhenAsked()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var snackbars = context.Render<MudSnackbarProvider>();
        var prompt = context.Render<AppUpdatePrompt>();
        context.JSInterop.VerifyInvoke("financeManager.subscribeAppUpdate");
        Assert.DoesNotContain("new version", snackbars.Markup);

        await prompt.InvokeAsync(prompt.Instance.ShowUpdate);
        await prompt.InvokeAsync(prompt.Instance.ShowUpdate);

        snackbars.WaitForAssertion(() => Assert.Contains("A new version is available.", snackbars.Markup));
        Assert.Single(context.Services.GetRequiredService<ISnackbar>().ShownSnackbars);
        context.JSInterop.VerifyNotInvoke("financeManager.applyAppUpdate");

        snackbars.FindAll("button").Single(button => button.TextContent.Trim() == "Reload").Click();

        snackbars.WaitForAssertion(() => context.JSInterop.VerifyInvoke("financeManager.applyAppUpdate"));
    }
}