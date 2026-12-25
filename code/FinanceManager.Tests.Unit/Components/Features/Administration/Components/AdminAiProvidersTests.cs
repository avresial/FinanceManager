using AngleSharp.Dom;
using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.Components.AiProviders;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public class AdminAiProvidersTests : BunitContext
{
    private const string _saveOrder = "PUT fallback";

    private readonly AiProvidersTestApi _api = new();
    private readonly ManualTimeProvider _clock = new();
    private readonly StatusMessages _messages;
    private IRenderedComponent<AdminAiProviders> _page = default!;

    public AdminAiProvidersTests()
    {
        _messages = this.AddStatusMessages();
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton(_api.CreateClient());
        Services.AddSingleton<TimeProvider>(_clock);
    }

    [Fact]
    public async Task Move_ShowsAndSavesTheNewOrderAndUndoRestoresIt()
    {
        var page = Open();

        await Press(page, "Move hub-one up");
        AssertOrder(page, "local-one", "hub-one", "vendor/alpha");
        Assert.Contains("hub-one moved to place 2.", (_messages.Current?.Text ?? string.Empty));

        await PressUndo();
        AssertOrder(page, "local-one", "vendor/alpha", "hub-one");
        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task Move_ClickedTwiceInTheSameSpot_MovesTheSameModelTwice()
    {
        var page = Open();

        await Press(page, "Move hub-one up");
        // The row has moved, so another model's button is under the pointer now.
        await Press(page, "Move vendor/alpha up");

        AssertOrder(page, "hub-one", "local-one", "vendor/alpha");
    }

    [Fact]
    public async Task Remove_DoubleClick_RemovesOneModel()
    {
        var page = Open();

        await Press(page, "Remove local-one from the order");
        await Press(page, "Remove vendor/alpha from the order");
        AssertOrder(page, "vendor/alpha", "hub-one");

        _clock.Advance(1600);
        await PressUndo();
        AssertOrder(page, "local-one", "vendor/alpha", "hub-one");
    }

    [Fact]
    public async Task LastModel_CannotBeRemoved()
    {
        _api.Order = ["GitHub>hub-one"];
        var page = Open();
        await Toggle(page, "GitHub");

        Assert.Contains("The only model, so it can't be removed", Row(page, "hub-one").TextContent);
        Assert.Equal("true", Button(page, "Remove hub-one from the order").GetAttribute("aria-disabled"));
        Assert.Empty(page.FindAll("#provider-GitHub [aria-label^='Remove']"));

        await Press(page, "Remove hub-one from the order");
        AssertOrder(page, "hub-one");
    }

    [Fact]
    public async Task AddForm_AddsTheChosenModelAtTheEnd()
    {
        var page = Open();
        await page.Find("[data-focus='add']").ClickAsync(Pointer());
        // OpenRouter is suggested, because it is on, has a key and has models left.
        await page.Find(".fm-add-form").SubmitAsync();
        Assert.Contains("Choose a model.", page.Find(".fm-add-form").TextContent);

        await Choose(page, "vendor/beta");
        await page.Find(".fm-add-form").SubmitAsync();

        AssertOrder(page, "local-one", "vendor/alpha", "hub-one", "vendor/beta");
        Assert.Contains("fm-order-row--new", Row(page, "vendor/beta").ClassName);
        Assert.Contains("vendor/beta added to the order.", (_messages.Current?.Text ?? string.Empty));
    }

    [Fact]
    public async Task AddForm_ThatFails_StaysOpenWithTheChoice()
    {
        var page = Open();
        await page.Find("[data-focus='add']").ClickAsync(Pointer());
        await Choose(page, "vendor/beta");
        _api.Fails = _ => true;

        await page.Find(".fm-add-form").SubmitAsync();

        Assert.Contains("Not saved. The order has not changed.", _messages.Current?.Text);
        Assert.Equal("vendor/beta", page.FindComponent<AiAddToOrderForm>().Instance.Form!.Model!.Model);
        AssertOrder(page, "local-one", "vendor/alpha", "hub-one");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FormProblem_LeavesWithItsForm(bool isNewModel)
    {
        var page = Open();
        if (isNewModel)
        {
            await Toggle(page, "Ollama");
            await page.Find("[data-focus='new:Ollama']").ClickAsync(Pointer());
            await page.Find("#fm-new-model-Ollama").InputAsync("tiny:1b");
        }
        else
        {
            await page.Find("[data-focus='add']").ClickAsync(Pointer());
            await Choose(page, "vendor/beta");
        }

        var form = isNewModel ? "#provider-Ollama .fm-model-form" : ".fm-add-form";
        _api.Fails = _ => true;
        await page.Find(form).SubmitAsync();
        Assert.Equal("Try again", _messages.Current?.ActionName);

        await page.FindAll($"{form} button").Single(button => button.TextContent.Trim() == "Cancel").ClickAsync(Pointer());

        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task Provider_AddsAModelToTheOrderAndRemovesItFromBoth()
    {
        var page = Open();
        await Toggle(page, "OpenRouter");

        await Press(page, "Add vendor/gamma to the order");
        AssertOrder(page, "local-one", "vendor/alpha", "hub-one", "vendor/gamma");

        await Press(page, "Remove vendor/gamma from OpenRouter and from the order", x: 500);
        AssertOrder(page, "local-one", "vendor/alpha", "hub-one");
        Assert.DoesNotContain("vendor/gamma", _api.ModelsOf("OpenRouter"));

        await PressUndo();
        AssertOrder(page, "local-one", "vendor/alpha", "hub-one", "vendor/gamma");
        Assert.Contains("vendor/gamma", _api.ModelsOf("OpenRouter"));
    }

    [Fact]
    public async Task NewModel_IsStoredWithItsProviderOnly()
    {
        var page = Open();
        await Toggle(page, "Ollama");
        await page.Find("[data-focus='new:Ollama']").ClickAsync(Pointer());
        await page.Find("#fm-new-model-Ollama").InputAsync("tiny:1b");
        await page.Find("#provider-Ollama .fm-model-form").SubmitAsync();

        Assert.Equal(["tiny:1b"], _api.ModelsOf("Ollama"));
        Assert.NotNull(Button(page, "Add tiny:1b to the order"));
        AssertOrder(page, "local-one", "vendor/alpha", "hub-one");
    }

    [Fact]
    public async Task MissingKey_ShowsInTheRowAndOpensTheKeyField()
    {
        _api.Change("LmStudio", dto => dto with { HasApiKey = false });
        var page = Open();
        Assert.Empty(page.FindAll("#fm-key-LmStudio"));

        await Row(page, "local-one").QuerySelector(".fm-order-link")!.ClickAsync(Pointer());
        Assert.Equal("Not saved here", page.Find("#fm-key-LmStudio").GetAttribute("placeholder"));

        await page.Find("#fm-key-LmStudio").InputAsync("invented-key");
        await page.Find("#provider-LmStudio .fm-settings").SubmitAsync();

        Assert.Equal("invented-key", _api.LastProviderRequest?.ApiKey);
        Assert.DoesNotContain("No key saved", page.Markup);
        Assert.DoesNotContain("invented-key", page.Markup);
    }

    [Fact]
    public async Task ProviderTurnedOff_SkipsItsModels()
    {
        var page = Open();

        await page.Find("[aria-label='LM Studio on']").ChangeAsync(false);

        Assert.Contains("Skipped: LM Studio is off", Row(page, "local-one").TextContent);
        Assert.Contains("fm-place--first", Row(page, "vendor/alpha").InnerHtml);
        Assert.False(_api.Providers["LmStudio"].IsEnabled);
    }

    [Fact]
    public void NoProviderThatCanAnswer_IsSaid()
    {
        // What the server reports for providers nobody has saved yet.
        foreach (var name in _api.Providers.Keys.ToList()) _api.Change(name, dto => dto with { IsEnabled = false, Models = [] });
        var page = Open();

        Assert.Contains("No model can answer, so AI features are off.", page.Markup);
        Assert.Contains("Off, 1 model", page.Markup);
        Assert.Equal(3, page.FindAll(".fm-order-warning").Count);
    }

    [Fact]
    public async Task FailedMove_PutsTheRowBackAndSaysSo()
    {
        var page = Open();
        _api.Fails = _ => true;

        await Press(page, "Move hub-one up");

        AssertOrder(page, "local-one", "vendor/alpha", "hub-one");
        page.WaitForAssertion(() => Assert.Contains("Not saved. The last saved order is back.", (_messages.Current?.Text ?? string.Empty)));
        Assert.Equal("Try again", _messages.Current?.ActionName);
        _api.Fails = _ => false;
        await _page.InvokeAsync(_messages.PressAsync);
        AssertOrder(page, "local-one", "hub-one", "vendor/alpha");
        Assert.Equal("Undo", _messages.Current?.ActionName);
    }

    [Fact]
    public async Task Settings_ShowSaveOnlyAfterAChangeAndKeepTypedValuesWhenSavingFails()
    {
        var page = Open();
        await Toggle(page, "GitHub");
        Assert.Empty(page.FindAll("#fm-url-GitHub, #fm-key-GitHub"));
        Assert.Empty(page.FindAll("#provider-GitHub .fm-settings-save .fm-fold--open"));

        await page.Find("#fm-timeout-GitHub").InputAsync("601");
        Assert.Single(page.FindAll("#provider-GitHub .fm-settings-save .fm-fold--open"));
        await page.Find("#provider-GitHub .fm-settings").SubmitAsync();
        Assert.Contains("Enter 1 to 600 seconds.", page.Markup);
        Assert.Empty(_api.Requests);

        _api.Fails = _ => true;
        await page.Find("#fm-timeout-GitHub").InputAsync("600");
        await page.Find("#provider-GitHub .fm-settings").SubmitAsync();
        Assert.Contains("GitHub Models was not saved.", (_messages.Current?.Text ?? string.Empty));
        Assert.Equal("600", page.Find("#fm-timeout-GitHub").GetAttribute("value"));

        _api.Fails = _ => false;
        await page.Find("#provider-GitHub .fm-settings").SubmitAsync();
        Assert.Equal(600, _api.Providers["GitHub"].RequestTimeoutSeconds);
        Assert.Equal("https://github.example.test/v1", _api.Providers["GitHub"].BaseUrl);
        Assert.Empty(page.FindAll("#provider-GitHub .fm-settings-save .fm-fold--open"));
    }

    [Fact]
    public async Task Settings_TriedAgain_SaveWhatIsTypedNow_AndCloseTheEdit()
    {
        var page = Open();
        await Toggle(page, "GitHub");
        await page.Find("#fm-timeout-GitHub").InputAsync("120");
        _api.Fails = _ => true;
        await page.Find("#provider-GitHub .fm-settings").SubmitAsync();
        Assert.Equal("Try again", _messages.Current?.ActionName);

        await page.Find("#fm-timeout-GitHub").InputAsync("240");
        _api.Fails = _ => false;
        await page.InvokeAsync(_messages.PressAsync);

        Assert.Equal(240, _api.Providers["GitHub"].RequestTimeoutSeconds);
        Assert.Equal("240", page.Find("#fm-timeout-GitHub").GetAttribute("value"));
        Assert.Empty(page.FindAll("#provider-GitHub .fm-settings-save .fm-fold--open"));
    }

    [Fact]
    public async Task LoadFails_SaysSoOnThePage_AndTriesAgain()
    {
        _api.FailsToRead = true;
        var page = Render<AdminAiProviders>();
        page.WaitForAssertion(() => Assert.Contains("Unable to load the AI providers.", page.Find(".mud-alert").TextContent));
        Assert.Null(_messages.Current);

        _api.FailsToRead = false;
        Render<MudPopoverProvider>();
        await page.Find(".mud-alert button").ClickAsync(new());
        page.WaitForElement(".fm-order-row");
    }

    [Fact]
    public async Task Drop_MovesTheRowAndSaves()
    {
        var page = Open();
        var order = page.FindComponent<AiAnswerOrder>();

        await page.InvokeAsync(() => order.Instance.PlaceCardAsync("GitHub>hub-one", "LmStudio>local-one"));
        Assert.Empty(_api.Requests);
        await page.InvokeAsync(() => order.Instance.DropCard("GitHub>hub-one"));
        AssertOrder(page, "hub-one", "local-one", "vendor/alpha");

        await page.InvokeAsync(() => order.Instance.StepCardAsync("GitHub>hub-one", 1));
        AssertOrder(page, "local-one", "hub-one", "vendor/alpha");
    }

    [Fact]
    public async Task QueuedMove_DoesNotSaveALaterRemoval()
    {
        var page = Open();
        await Toggle(page, "OpenRouter");
        // The removal's own order is the third to be saved, after the two moves.
        _api.Fails = request => request == _saveOrder && _api.Requests.Count(sent => sent == _saveOrder) == 3;
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;

        Task[] presses =
        [
            Press(page, "Move hub-one up"),
            Press(page, "Move hub-one up"),
            Press(page, "Remove vendor/alpha from OpenRouter and from the order", x: 500),
        ];
        gate.SetResult();
        await Task.WhenAll(presses);

        Assert.Contains("Not saved. Nothing has changed.", (_messages.Current?.Text ?? string.Empty));
        AssertOrder(page, "hub-one", "local-one", "vendor/alpha");
    }

    [Fact]
    public async Task Undo_WhileTheChangeIsBeingSaved_KeepsALaterMove()
    {
        var page = Open();
        await Toggle(page, "OpenRouter");
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;

        Task[] presses =
        [
            Press(page, "Add vendor/gamma to the order"),
            PressUndo(),
            Press(page, "Move hub-one up", x: 500),
        ];
        gate.SetResult();
        await Task.WhenAll(presses);

        AssertOrder(page, "local-one", "hub-one", "vendor/alpha");
    }

    [Fact]
    public async Task AddForm_ModelAddedMeanwhile_IsNotSavedTwice()
    {
        var page = Open();
        await Toggle(page, "OpenRouter");
        await page.Find("[data-focus='add']").ClickAsync(Pointer());
        await Choose(page, "vendor/beta");
        await Press(page, "Add vendor/beta to the order");

        await page.Find(".fm-add-form").SubmitAsync();

        AssertOrder(page, "local-one", "vendor/alpha", "hub-one", "vendor/beta");
        Assert.Equal("Undo", _messages.Current?.ActionName);
        _messages.Close(_messages.Current!);
        Assert.Contains("vendor/beta is already in the order.", _messages.Current?.Text);
    }

    [Fact]
    public async Task AddForm_ModelRemovedMeanwhile_IsNotSaved()
    {
        var page = Open();
        await Toggle(page, "OpenRouter");
        await page.Find("[data-focus='add']").ClickAsync(Pointer());
        await Choose(page, "vendor/beta");
        await Press(page, "Remove vendor/beta from OpenRouter");

        await page.Find(".fm-add-form").SubmitAsync();

        AssertOrder(page, "local-one", "vendor/alpha", "hub-one");
        Assert.Equal("Undo", _messages.Current?.ActionName);
        _messages.Close(_messages.Current!);
        Assert.Contains("OpenRouter no longer has vendor/beta.", _messages.Current?.Text);
    }

    [Fact]
    public async Task AddingAModelThatIsOff_WhenOnlyTheOrderFails_SaysThatItIsOnNow()
    {
        SwitchOff("vendor/gamma");
        var page = Open();
        await Toggle(page, "OpenRouter");
        _api.Fails = request => request == _saveOrder;

        await Press(page, "Add vendor/gamma to the order");

        AssertOrder(page, "local-one", "vendor/alpha", "hub-one");
        Assert.Contains("vendor/gamma is on now, but it was not added to the order.", (_messages.Current?.Text ?? string.Empty));
    }

    [Fact]
    public async Task UndoOfAddingAModelThatWasOff_WhenTheOrderFails_ShowsItOnAsSaved()
    {
        SwitchOff("vendor/gamma");
        var page = Open();
        await Toggle(page, "OpenRouter");
        await Press(page, "Add vendor/gamma to the order");
        _api.Fails = request => request == _saveOrder;

        await PressUndo();

        AssertOrder(page, "local-one", "vendor/alpha", "hub-one", "vendor/gamma");
        Assert.True(_api.Providers["OpenRouter"].Models.Single(model => model.ModelName == "vendor/gamma").IsEnabled);
        Assert.DoesNotContain("model is off", Row(page, "vendor/gamma").TextContent);
    }

    [Fact]
    public async Task FailedSave_AfterLeavingThePage_ShowsNothing()
    {
        var page = Open();
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;
        _api.Fails = _ => true;
        var press = Press(page, "Move hub-one up");
        await DisposeComponentsAsync();
        var scriptCalls = JSInterop.Invocations.Count;

        gate.SetResult();
        await press;

        Assert.Equal([_saveOrder], _api.Requests);
        Assert.Null(_messages.Current);
        Assert.Equal(scriptCalls, JSInterop.Invocations.Count);
    }

    [Fact]
    public async Task FailedSave_KeepsTheUndoOfANewerChange()
    {
        var page = Open();
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;
        _api.Fails = _ => _api.Requests.Count == 1;

        Task[] presses = [Press(page, "Move hub-one up"), Press(page, "Remove vendor/alpha from the order", x: 500)];
        gate.SetResult();
        await Task.WhenAll(presses);

        Assert.Equal("Undo", _messages.Current?.ActionName);
        AssertOrder(page, "local-one", "hub-one");
        await PressUndo();
        Assert.Contains("Not saved. The last saved order is back.", _messages.Current?.Text);
        // Back in the place it was removed from, after the move that failed.
        AssertOrder(page, "local-one", "hub-one", "vendor/alpha");
    }

    [Fact]
    public async Task NewModel_SavedWhileAnotherFormIsOpen_LeavesThatFormOpen()
    {
        var page = Open();
        await Toggle(page, "Ollama");
        await Toggle(page, "GitHub");
        await page.Find("[data-focus='new:Ollama']").ClickAsync(Pointer());
        await page.Find("#fm-new-model-Ollama").InputAsync("tiny:1b");
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;

        var submit = page.Find("#provider-Ollama .fm-model-form").SubmitAsync();
        await page.Find("[data-focus='new:GitHub']").ClickAsync(Pointer());
        await page.Find("#fm-new-model-GitHub").InputAsync("draft");
        gate.SetResult();
        await submit;

        Assert.Equal(["tiny:1b"], _api.ModelsOf("Ollama"));
        var form = page.FindComponents<AiProviderModels>().Single(models => models.Instance.Provider.Name == "GitHub").Instance.Form;
        Assert.Equal("draft", form?.Name);
    }

    [Fact]
    public async Task NewModel_FailedWhileAnotherFormIsOpen_OffersNothingToTryAgain()
    {
        var page = Open();
        await Toggle(page, "Ollama");
        await Toggle(page, "GitHub");
        await page.Find("[data-focus='new:Ollama']").ClickAsync(Pointer());
        await page.Find("#fm-new-model-Ollama").InputAsync("tiny:1b");
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;
        _api.Fails = _ => true;

        var submit = page.Find("#provider-Ollama .fm-model-form").SubmitAsync();
        await page.Find("[data-focus='new:GitHub']").ClickAsync(Pointer());
        gate.SetResult();
        await submit;

        Assert.Contains("Not saved.", _messages.Current?.Text);
        Assert.Null(_messages.Current?.ActionName);
    }

    [Fact]
    public async Task Settings_SavedAfterAFailureThatStillWaits_TellNoFailureAnyMore()
    {
        var page = Open();
        await Toggle(page, "GitHub");
        await Press(page, "Move hub-one up");
        Assert.Equal("Undo", _messages.Current?.ActionName);
        await page.Find("#fm-timeout-GitHub").InputAsync("120");
        _api.Fails = _ => true;
        await page.Find("#provider-GitHub .fm-settings").SubmitAsync();
        _api.Fails = _ => false;
        await page.Find("#provider-GitHub .fm-settings").SubmitAsync();

        await page.InvokeAsync(() => _messages.Close(_messages.Current!));

        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task Fields_CannotBeChangedWhileTheyAreBeingSaved()
    {
        var page = Open();
        await Toggle(page, "GitHub");
        await page.Find("#fm-timeout-GitHub").InputAsync("120");
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;

        var submit = page.Find("#provider-GitHub .fm-settings").SubmitAsync();
        Assert.True(page.Find("#fm-timeout-GitHub").HasAttribute("readonly"));
        gate.SetResult();
        await submit;

        Assert.False(page.Find("#fm-timeout-GitHub").HasAttribute("readonly"));
    }

    private void SwitchOff(string model) => _api.Change("OpenRouter",
        dto => dto with { Models = [.. dto.Models.Select(stored => stored.ModelName == model ? stored with { IsEnabled = false } : stored)] });

    private IRenderedComponent<AdminAiProviders> Open()
    {
        Render<MudPopoverProvider>();
        var page = _page = Render<AdminAiProviders>();
        page.WaitForElement(".fm-order-row");
        return page;
    }

    private static MouseEventArgs Pointer(double x = 100) => new() { Detail = 1, ClientX = x };

    private static IElement Button(IRenderedComponent<AdminAiProviders> page, string label) => page.Find($"[aria-label='{label}']");

    private static Task Press(IRenderedComponent<AdminAiProviders> page, string label, double x = 100) =>
        Button(page, label).ClickAsync(Pointer(x));

    private Task PressUndo() => _page.InvokeAsync(_messages.PressAsync);

    private static Task Toggle(IRenderedComponent<AdminAiProviders> page, string provider) =>
        page.Find($"[data-focus='provider:{provider}']").ClickAsync(Pointer());

    private static Task Choose(IRenderedComponent<AdminAiProviders> page, string model)
    {
        var select = page.FindComponents<MudSelect<string>>().Single(select => select.Instance.Placeholder == "Choose a model");
        return page.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(model));
    }

    private static IElement Row(IRenderedComponent<AdminAiProviders> page, string model) =>
        page.FindAll(".fm-order-row").Single(row => row.QuerySelector(".fm-order-name")!.TextContent == model);

    private void AssertOrder(IRenderedComponent<AdminAiProviders> page, params string[] models) => page.WaitForAssertion(() =>
    {
        Assert.Equal(models, page.FindAll(".fm-order-name").Select(name => name.TextContent));
        Assert.Equal(models, _api.Order.Select(entry => entry.Split('>')[1]));
    });
}