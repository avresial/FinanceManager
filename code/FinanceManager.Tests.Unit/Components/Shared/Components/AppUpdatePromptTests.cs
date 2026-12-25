using Bunit;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Components.Shared.Components.Status;
using FinanceManager.Components.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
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
        context.Services.AddScoped<StatusMessages>();
        var messages = context.Services.GetRequiredService<StatusMessages>();
        var bar = context.Render<StatusBar>();
        var prompt = context.Render<AppUpdatePrompt>();
        context.JSInterop.VerifyInvoke("financeManager.subscribeAppUpdate");
        var isSent = false;
        messages.Delete("rent", "Rent", () =>
        {
            isSent = true;
            return Task.FromResult<string?>(null);
        });

        await prompt.InvokeAsync(prompt.Instance.ShowUpdate);
        await prompt.InvokeAsync(prompt.Instance.ShowUpdate);
        Assert.Equal("Rent deleted.", messages.Current?.Text);
        messages.Show("Rule saved.");
        messages.Close(messages.Current!);

        bar.WaitForAssertion(() => Assert.Contains("A new version is available.", bar.Markup));
        context.JSInterop.VerifyNotInvoke("financeManager.applyAppUpdate");
        bar.FindAll("button").Single(button => button.TextContent.Trim() == "Reload").Click();

        bar.WaitForAssertion(() => context.JSInterop.VerifyInvoke("financeManager.applyAppUpdate"));
        Assert.True(isSent);
        Assert.Null(messages.Current);
    }
}