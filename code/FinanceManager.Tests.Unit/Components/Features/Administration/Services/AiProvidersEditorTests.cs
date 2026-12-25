using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Services;

[Trait("Category", "Unit")]
public class AiProvidersEditorTests
{
    private const string _saveOrder = "PUT fallback";

    private static readonly AiModelKey _local = new("LmStudio", "local-one");
    private static readonly AiModelKey _alpha = new("OpenRouter", "vendor/alpha");
    private static readonly AiModelKey _beta = new("OpenRouter", "vendor/beta");
    private static readonly AiModelKey _hub = new("GitHub", "hub-one");

    private readonly AiProvidersTestApi _api = new();
    private readonly Lazy<AiProvidersEditor> _lazyEditor;

    public AiProvidersEditorTests() => _lazyEditor = new(() => new(_api.CreateClient(), new(_api.Configuration)));

    private AiProvidersEditor Editor => _lazyEditor.Value;
    private AiProvidersBoard Board => Editor.Board;

    [Fact]
    public async Task Move_SavesTheOrderAndUndoRestoresIt()
    {
        var change = Editor.Move(_hub, 0)!;
        Assert.Equal("hub-one moved to place 1.", change.Message);
        Assert.Equal([_hub, _local, _alpha], Board.Order);

        Assert.Null(await change.Saved);
        AssertSavedOrder(_hub, _local, _alpha);

        await Undo(change);
        AssertSavedOrder(_local, _alpha, _hub);
    }

    [Fact]
    public void Move_TellsTheNumberOfTheRow_NotCountingSkippedModels()
    {
        _api.Change("LmStudio", dto => dto with { IsEnabled = false });

        Assert.Equal("hub-one moved to place 1.", Editor.Move(_hub, 1)!.Message);
        Assert.Equal(1, Board.NumberOf(_hub));
        Assert.Equal("local-one moved.", Editor.Move(_local, 2)!.Message);
    }

    [Fact]
    public void Move_ToTheSamePlace_IsNoChange() => Assert.Null(Editor.Move(_hub, 5));

    [Fact]
    public async Task QuickMoves_AreSentOneAfterAnotherAndTheNewestOrderWins()
    {
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;

        var first = Editor.Move(_hub, 1)!.Saved;
        var second = Editor.Move(_hub, 0)!.Saved;
        var third = Editor.Move(_alpha, 1)!.Saved;
        Assert.Single(_api.Requests);
        gate.SetResult();

        Assert.All(await Task.WhenAll(first, second, third), Assert.Null);
        // The one in the middle was already out of date.
        Assert.Equal([_saveOrder, _saveOrder], _api.Requests);
        AssertSavedOrder(_hub, _alpha, _local);
    }

    [Fact]
    public async Task Move_ThatFails_PutsBackTheLastSavedOrder()
    {
        await Editor.Move(_hub, 1)!.Saved;
        _api.Fails = _ => true;

        Assert.Equal("Not saved. The last saved order is back.", await Editor.Move(_hub, 0)!.Saved);
        AssertSavedOrder(_local, _hub, _alpha);
    }

    [Fact]
    public async Task FailedMove_FollowedByOneThatWorks_KeepsTheNewestOrder()
    {
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;
        _api.Fails = _ => _api.Requests.Count == 1;

        var first = Editor.Move(_hub, 1)!.Saved;
        var second = Editor.Move(_hub, 0)!.Saved;
        gate.SetResult();

        Assert.All(await Task.WhenAll(first, second), Assert.Null);
        AssertSavedOrder(_hub, _local, _alpha);
    }

    [Fact]
    public async Task AddToOrder_PutsTheModelAtTheEndAndTurnsItOn()
    {
        _api.Change("OpenRouter", dto => dto with { Models = [dto.Models[0], dto.Models[1] with { IsEnabled = false }] });

        var change = Editor.AddToOrder(_beta);
        Assert.Null(await change.Saved);

        AssertSavedOrder(_local, _alpha, _hub, _beta);
        Assert.True(_api.Providers["OpenRouter"].Models[1].IsEnabled);

        await Undo(change);
        AssertSavedOrder(_local, _alpha, _hub);
        Assert.False(_api.Providers["OpenRouter"].Models[1].IsEnabled);
    }

    [Fact]
    public async Task AddToOrder_ThatFails_LeavesTheOrder()
    {
        _api.Fails = _ => true;

        Assert.NotNull(await Editor.AddToOrder(_beta).Saved);
        AssertSavedOrder(_local, _alpha, _hub);
    }

    [Fact]
    public async Task SaveToOrder_ShowsTheModelOnlyWhenItIsSaved()
    {
        _api.Fails = _ => true;
        Assert.NotNull(await Editor.AddToOrder(_beta, showsAtOnce: false).Saved);
        AssertSavedOrder(_local, _alpha, _hub);

        _api.Fails = _ => false;
        var add = Editor.AddToOrder(_beta, showsAtOnce: false);
        Assert.Null(await add.Saved);
        AssertSavedOrder(_local, _alpha, _hub, _beta);
    }

    [Fact]
    public async Task RemoveFromOrder_KeepsTheModelWithItsProvider()
    {
        var change = Editor.RemoveFromOrder(_alpha)!;
        await change.Saved;

        AssertSavedOrder(_local, _hub);
        Assert.Contains(_alpha.Model, _api.ModelsOf("OpenRouter"));
        Assert.Contains(_alpha, Board.ModelsOf(Board.ProviderOf(_alpha)!));

        await Undo(change);
        AssertSavedOrder(_local, _alpha, _hub);
    }

    [Fact]
    public async Task RemoveFromOrder_ModelFromTheAppSettings_IsStoredWithItsProviderFirst()
    {
        _api.Order = ["Ollama>from-settings", _alpha.Id];

        Assert.Null(await Editor.RemoveFromOrder(new("Ollama", "from-settings"))!.Saved);

        Assert.Equal(["POST Ollama/models", _saveOrder], _api.Requests);
        Assert.Equal(["from-settings"], _api.ModelsOf("Ollama"));
        AssertSavedOrder(_alpha);
    }

    [Fact]
    public void OnlyModelInTheOrder_CannotBeRemoved()
    {
        _api.Order = [_alpha.Id];

        Assert.Null(Editor.RemoveFromOrder(_alpha));
        Assert.Null(Editor.RemoveFromProvider(_alpha));
        Assert.Equal([_alpha], Board.Order);
    }

    [Fact]
    public async Task RemoveFromProvider_SavesTheOrderFirstAndUndoRestoresBoth()
    {
        var change = Editor.RemoveFromProvider(_alpha)!;
        Assert.Equal("vendor/alpha removed from OpenRouter and from the order.", change.Message);
        Assert.Null(await change.Saved);

        Assert.Equal(_saveOrder, _api.Requests[0]);
        Assert.StartsWith("DELETE OpenRouter/models/", _api.Requests[1]);
        AssertSavedOrder(_local, _hub);
        Assert.DoesNotContain(_alpha.Model, _api.ModelsOf("OpenRouter"));

        await Undo(change);
        AssertSavedOrder(_local, _alpha, _hub);
        Assert.Contains(_alpha.Model, _api.ModelsOf("OpenRouter"));
        Assert.Equal("vendor/alpha", Board.ModelsOf(Board.ProviderOf(_alpha)!)[0].Model);
    }

    [Fact]
    public async Task RemoveFromProvider_WhenTheOrderIsNotSaved_ChangesNothing()
    {
        _api.Fails = request => request == _saveOrder;

        Assert.Equal("Not saved. Nothing has changed.", await Editor.RemoveFromProvider(_alpha)!.Saved);

        Assert.Equal([_saveOrder], _api.Requests);
        AssertSavedOrder(_local, _alpha, _hub);
        Assert.Contains(_alpha, Board.ModelsOf(Board.ProviderOf(_alpha)!));
    }

    [Fact]
    public async Task RemoveFromProvider_WhenOnlyTheOrderIsSaved_SaysSo()
    {
        _api.Fails = request => request.StartsWith("DELETE", StringComparison.Ordinal);

        Assert.Equal("vendor/alpha left the order, but it is still with OpenRouter. Try to remove it again.",
            await Editor.RemoveFromProvider(_alpha)!.Saved);

        AssertSavedOrder(_local, _hub);
        Assert.Contains(_alpha, Board.FreeModelsOf(Board.ProviderOf(_alpha)!));
    }

    [Theory]
    [InlineData("POST OpenRouter/models", "Not saved. vendor/alpha is still removed.", false)]
    [InlineData(_saveOrder, "vendor/alpha is back with OpenRouter, but not in the order. Add it to the order again.", true)]
    public async Task UndoOfARemoval_ThatFails_SaysWhatIsBack(string failing, string problem, bool isBackWithProvider)
    {
        var change = Editor.RemoveFromProvider(_alpha)!;
        await change.Saved;
        _api.Fails = request => request == failing;

        Assert.Equal(problem, await change.Undo!()!.Saved);

        AssertSavedOrder(_local, _hub);
        Assert.Equal(isBackWithProvider, Board.ModelsOf(Board.ProviderOf(_alpha)!).Contains(_alpha));
        Assert.Equal(isBackWithProvider, _api.ModelsOf("OpenRouter").Contains(_alpha.Model));
    }

    [Fact]
    public async Task UndoOfARemoval_KeepsAModelThatWasOffSwitchedOff()
    {
        _api.Change("OpenRouter", dto => dto with { Models = [.. dto.Models.Select(model => model with { IsEnabled = model.ModelName != _beta.Model })] });
        var change = Editor.RemoveFromProvider(_beta)!;
        await change.Saved;

        await Undo(change);

        Assert.False(_api.Providers["OpenRouter"].Models.Single(model => model.ModelName == _beta.Model).IsEnabled);
    }

    [Fact]
    public async Task RemoveFromProvider_ModelStoredTwice_RemovesBoth()
    {
        _api.Change("GitHub", dto => dto with { Models = [new(1, "hub-one", true), new(2, "Hub-One", true)] });

        Assert.Null(await Editor.RemoveFromProvider(_hub)!.Saved);

        Assert.Empty(_api.ModelsOf("GitHub"));
    }

    [Fact]
    public async Task ModelStoredTwiceWithOneOff_IsLeftAloneByOtherChanges()
    {
        _api.Change("GitHub", dto => dto with { Models = [new(1, "hub-one", true), new(2, "Hub-One", false)] });

        await Editor.Move(_hub, 0)!.Saved;

        Assert.Equal([_saveOrder], _api.Requests);
    }

    [Fact]
    public async Task ModelStoredTwice_WhenTheSecondRequestFails_ShowsWhatWasSaved()
    {
        _api.Change("GitHub", dto => dto with { Models = [new(1, "hub-one", false), new(2, "Hub-One", true)] });
        _api.Fails = request => request == "PUT GitHub/models/2";

        // The other one was on already, so everything is stored as wanted.
        Assert.Null(await Editor.TurnModelOn(_hub).Saved);

        Assert.False(Board.IsModelOff(_hub));
    }

    [Fact]
    public async Task Undo_OfARemovalWhoseAnswerWasLost_IsStillSaved()
    {
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;
        _api.LosesAnswer = _ => _api.Requests.Count == 1;

        var removal = Editor.RemoveFromOrder(_alpha)!;
        var undo = removal.Undo!()!;
        gate.SetResult();
        await Task.WhenAll(removal.Saved, undo.Saved);

        AssertSavedOrder(_local, _alpha, _hub);
    }

    [Fact]
    public async Task ReloadThatFailedToo_IsRepeatedBeforeTheNextChange()
    {
        _api.LosesAnswer = _ => true;
        _api.FailsToRead = true;
        Assert.NotNull(await Editor.RemoveFromOrder(_alpha)!.Saved);

        // Still without a connection: nothing is sent on top of an unknown state.
        Assert.NotNull(await Editor.Move(_hub, 0)!.Saved);
        Assert.Equal([_saveOrder], _api.Requests);

        _api.LosesAnswer = _ => false;
        _api.FailsToRead = false;
        Assert.Null(await Editor.Move(_hub, 0)!.Saved);

        AssertSavedOrder(_hub, _local);
    }

    [Fact]
    public async Task Undo_OfARefusedChange_ChangesNothing()
    {
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;
        _api.Fails = _ => _api.Requests.Count == 1;

        var removal = Editor.RemoveFromOrder(_alpha)!;
        var add = Editor.AddToOrder(_alpha);
        var undo = add.Undo!()!;
        gate.SetResult();

        Assert.NotNull(await removal.Saved);
        Assert.Equal("vendor/alpha is already in the order.", await add.Saved);
        Assert.Null(await undo.Saved);
        Assert.Equal([_saveOrder], _api.Requests);
        AssertSavedOrder(_local, _alpha, _hub);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removal_OfTheOnlySavedModel_IsRefused(bool fromProvider)
    {
        _api.Order = [_hub.Id];
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;
        _api.Fails = _ => _api.Requests.Count == 1;

        var add = Editor.AddToOrder(_alpha);
        var removal = (fromProvider ? Editor.RemoveFromProvider(_hub) : Editor.RemoveFromOrder(_hub))!;
        gate.SetResult();

        Assert.NotNull(await add.Saved);
        Assert.Equal("Not saved. The only model in the order has to stay.", await removal.Saved);
        Assert.Equal([_saveOrder], _api.Requests);
        AssertSavedOrder(_hub);
    }

    [Fact]
    public async Task LostAnswer_ToAChangeThatWasSaved_IsNoFailure()
    {
        _api.LosesAnswer = _ => true;
        var openRouter = Board.FindProvider("OpenRouter")!;

        Assert.Null(await Editor.Move(_hub, 0)!.Saved);
        Assert.Null(await Editor.AddModel(new("Ollama", "tiny:1b")).Saved);
        // Nobody can see whether a new key arrived.
        Assert.NotNull(await Editor.SaveSettings(openRouter, new(openRouter.BaseUrl, "invented-key", 180)).Saved);

        AssertSavedOrder(_hub, _local, _alpha);
    }

    [Fact]
    public async Task FailedChange_IsDroppedWithoutTouchingTheOthers()
    {
        var gate = new TaskCompletionSource();
        _api.Gate = gate.Task;
        _api.Fails = request => request.StartsWith("PUT OpenRouter/models", StringComparison.Ordinal);
        _api.Change("OpenRouter", dto => dto with { Models = [dto.Models[0], dto.Models[1] with { IsEnabled = false }] });

        var add = Editor.AddToOrder(_beta);
        var move = Editor.Move(_hub, 0)!;
        Assert.Equal([_hub, _local, _alpha, _beta], Board.Order);
        gate.SetResult();

        Assert.NotNull(await add.Saved);
        Assert.Null(await move.Saved);
        AssertSavedOrder(_hub, _local, _alpha);
    }

    [Fact]
    public async Task AddModel_StoresItWithoutTouchingTheOrderAndCanBeUndone()
    {
        var change = Editor.AddModel(new("Ollama", "tiny:1b"));
        Assert.Null(await change.Saved);
        Assert.Equal(["tiny:1b"], _api.ModelsOf("Ollama"));
        AssertSavedOrder(_local, _alpha, _hub);

        // The API does not return the new id, so it is looked up.
        await Undo(change);
        Assert.Empty(_api.ModelsOf("Ollama"));
    }

    [Fact]
    public async Task AddModel_ThatFails_AddsNothing()
    {
        _api.Fails = _ => true;

        Assert.NotNull(await Editor.AddModel(new("Ollama", "tiny:1b")).Saved);
        Assert.Empty(Board.ModelsOf(Board.FindProvider("Ollama")!));
    }

    [Fact]
    public async Task SetProviderEnabled_SendsTheOtherSettingsUnchangedAndNoKey()
    {
        var gitHub = Board.FindProvider("GitHub")!;
        var change = Editor.SetProviderEnabled(gitHub, false);

        Assert.Null(await change.Saved);

        Assert.Equal(new("https://github.example.test/v1", null, 180, false), _api.LastProviderRequest);
        await Undo(change);
        Assert.True(_api.Providers["GitHub"].IsEnabled);
    }

    [Fact]
    public async Task SetProviderEnabled_ThatFails_SwitchesBack()
    {
        _api.Fails = _ => true;
        var openRouter = Board.FindProvider("OpenRouter")!;

        Assert.Equal("Not saved. OpenRouter is still on.", await Editor.SetProviderEnabled(openRouter, false).Saved);
        Assert.True(openRouter.IsEnabled);
    }

    [Fact]
    public async Task TurnModelOn_SavesIt()
    {
        _api.Change("GitHub", dto => dto with { Models = [dto.Models[0] with { IsEnabled = false }] });

        Assert.Null(await Editor.TurnModelOn(_hub).Saved);

        Assert.True(_api.Providers["GitHub"].Models[0].IsEnabled);
        Assert.False(Board.IsSkipped(_hub));
    }

    [Fact]
    public async Task SaveSettings_CanBeUndoneUnlessAKeyWasReplaced()
    {
        var openRouter = Board.FindProvider("OpenRouter")!;
        var change = Editor.SaveSettings(openRouter, new("https://other.example.test", null, 60));
        Assert.Null(await change.Saved);
        Assert.Equal(60, _api.Providers["OpenRouter"].RequestTimeoutSeconds);

        await Undo(change);
        Assert.Equal(180, _api.Providers["OpenRouter"].RequestTimeoutSeconds);
        Assert.Equal("https://openrouter.example.test/v1", openRouter.BaseUrl);

        var replaced = Editor.SaveSettings(openRouter, new(openRouter.BaseUrl, "invented-key", 180));
        Assert.Null(await replaced.Saved);
        Assert.Null(replaced.Undo);
        // The page cannot see that the key differs, so it is always sent.
        Assert.Equal("invented-key", _api.LastProviderRequest?.ApiKey);
    }

    private static async Task Undo(AiChange change)
    {
        var undone = change.Undo!()!;
        Assert.Null(undone.Message);
        Assert.Null(await undone.Saved);
    }

    private void AssertSavedOrder(params AiModelKey[] expected)
    {
        Assert.Equal(expected, Board.Order);
        Assert.Equal(expected.Select(key => key.Id), _api.Order);
    }
}