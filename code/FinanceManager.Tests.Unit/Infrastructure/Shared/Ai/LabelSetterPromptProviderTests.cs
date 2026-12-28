using FinanceManager.Infrastructure.Shared.Ai;

namespace FinanceManager.Tests.Unit.Infrastructure.Shared.Ai;

public sealed class LabelSetterPromptProviderTests
{
    [Fact]
    public async Task BuildPromptAsync_LoadsDeployedTemplateAndSubstitutesInputs()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var promptPath = Path.Combine(AppContext.BaseDirectory, "Prompts", "label-setter-prompt.txt");
        Assert.True(File.Exists(promptPath), $"Expected deployed label setter prompt at '{promptPath}'.");

        var template = await File.ReadAllTextAsync(promptPath, cancellationToken);
        const string availableLabels = "Groceries\nTransport";
        const string entriesCsv = "123,2026-12-01,Corner Shop,-12.50,PLN";
        var expectedPrompt = template
            .Replace("{available_labels}", availableLabels, StringComparison.Ordinal)
            .Replace("{entries_csv}", entriesCsv, StringComparison.Ordinal);

        var provider = new LabelSetterPromptProvider();
        var prompt = await provider.BuildPromptAsync(availableLabels, entriesCsv, cancellationToken);

        Assert.Equal(expectedPrompt, prompt);
        Assert.DoesNotContain("{available_labels}", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("{entries_csv}", prompt, StringComparison.Ordinal);
    }
}