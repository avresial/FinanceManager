using FinanceManager.Components.Features.Administration.Models;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Models;

[Trait("Category", "Unit")]
public class AiProvidersBoardTests
{
    private static readonly AiModelKey _local = new("LmStudio", "local-one");
    private static readonly AiModelKey _alpha = new("OpenRouter", "vendor/alpha");
    private static readonly AiModelKey _hub = new("GitHub", "hub-one");

    private readonly AiProvidersTestApi _api = new();

    private AiProvidersBoard Board => new(_api.Configuration);

    [Fact]
    public void Order_LeavesOutDuplicateAndBlankEntriesAndIgnoresCase()
    {
        _api.Order = ["lmstudio>local-one", "LmStudio>LOCAL-ONE", "GitHub> ", "OpenRouter> vendor/alpha "];

        Assert.Equal([_local, _alpha], Board.Order);
        Assert.Equal("LmStudio", Board.Order[0].Provider);
    }

    [Theory]
    [InlineData(0, "GitHub>hub-one,LmStudio>local-one,OpenRouter>vendor/alpha")]
    [InlineData(1, "LmStudio>local-one,GitHub>hub-one,OpenRouter>vendor/alpha")]
    [InlineData(9, "LmStudio>local-one,OpenRouter>vendor/alpha,GitHub>hub-one")]
    public void Move_PutsTheModelInThePlace(int place, string expected) =>
        Assert.Equal(expected, string.Join(',', AiProvidersBoard.Move(Board.Order, _hub, place).Select(key => key.Id)));

    [Fact]
    public void Move_UnknownModel_ChangesNothing()
    {
        var order = Board.Order;
        Assert.Same(order, AiProvidersBoard.Move(order, new("GitHub", "other"), 0));
    }

    [Fact]
    public void Preview_ShowsTheDropWithoutChangingTheOrder()
    {
        var board = Board;
        board.Preview(_hub, 0);

        Assert.Equal([_hub, _local, _alpha], board.Shown);
        Assert.Equal([_local, _alpha, _hub], board.Order);
        Assert.Equal(0, board.EndPreview(_hub));
        Assert.Equal(board.Order, board.Shown);
    }

    [Fact]
    public void Preview_FollowsAnOrderThatChangesDuringTheDrag()
    {
        var board = Board;
        board.Preview(_alpha, 2);

        board.State = board.State with { Order = [_hub, _local, _alpha] };
        Assert.Equal([_hub, _local, _alpha], board.Shown);
        board.State = board.State with { Order = [_alpha, _hub, _local] };
        Assert.Equal([_hub, _local, _alpha], board.Shown);
    }

    [Fact]
    public void SkippedModel_HasNoNumberAndTheOthersMoveUp()
    {
        _api.Change("LmStudio", dto => dto with { IsEnabled = false });
        var board = Board;

        Assert.True(board.IsSkipped(_local));
        Assert.Null(board.NumberOf(_local));
        Assert.Equal(1, board.NumberOf(_alpha));
        Assert.Equal(3, board.NextNumberFor(board.FindProvider("OpenRouter")!));
        Assert.Null(board.NextNumberFor(board.FindProvider("LmStudio")!));
    }

    [Fact]
    public void ModelThatIsOff_IsSkipped()
    {
        _api.Change("GitHub", dto => dto with { Models = [new(5, "Hub-One", false)] });

        Assert.True(Board.IsModelOff(_hub));
        Assert.True(Board.IsSkipped(_hub));
    }

    [Fact]
    public void MissingKey_CannotAnswerButKeepsItsNumber()
    {
        _api.Change("LmStudio", dto => dto with { HasApiKey = false });
        _api.Order = [_local.Id];

        Assert.Equal(1, Board.NumberOf(_local));
        Assert.False(Board.CanAnswer(_local));
        Assert.False(Board.HasAnswer);
    }

    [Fact]
    public void GitHubAndOllama_NeverMissAKey()
    {
        Assert.False(Board.FindProvider("GitHub")!.LacksApiKey);
        Assert.False(Board.FindProvider("Ollama")!.LacksApiKey);
        Assert.False(Board.FindProvider("GitHub")!.UsesBaseUrl);
    }

    [Fact]
    public void UnknownProviderInTheOrder_IsSkipped()
    {
        _api.Order = ["Retired>old", _alpha.Id];

        Assert.True(Board.IsSkipped(new("Retired", "old")));
        Assert.Equal("Retired", Board.DisplayNameOf(new("Retired", "old")));
    }

    [Fact]
    public void OnlyModelInTheOrder_IsRecognised()
    {
        Assert.False(Board.IsOnlyModelInOrder(_local));
        _api.Order = [_local.Id];
        Assert.True(Board.IsOnlyModelInOrder(_local));
        Assert.False(Board.IsOnlyModelInOrder(_alpha));
    }

    [Fact]
    public void ModelsOf_ListsModelsOfTheOrderThatAreNotStored()
    {
        _api.Order = ["Ollama>from-settings", _alpha.Id];
        var board = Board;

        Assert.Equal(["from-settings"], board.ModelsOf(board.FindProvider("Ollama")!).Select(key => key.Model));
        Assert.Equal(["vendor/beta", "vendor/gamma"], board.FreeModelsOf(board.FindProvider("OpenRouter")!).Select(key => key.Model));
    }

    [Fact]
    public void SuggestProvider_PrefersOneThatCanAnswerAndHasFreeModels()
    {
        Assert.Equal("OpenRouter", Board.SuggestProvider()?.Name);

        _api.Order = [_alpha.Id];
        _api.Change("OpenRouter", dto => dto with { HasApiKey = false });
        Assert.Equal("GitHub", Board.SuggestProvider()?.Name);

        _api.Order = [_alpha.Id, _hub.Id, _local.Id];
        Assert.Equal("OpenRouter", Board.SuggestProvider()?.Name);
    }

    [Theory]
    [InlineData("  ", "Enter the model name.")]
    [InlineData(" Hub-One ", "GitHub Models already has this model.")]
    public void NewModel_WithoutANewName_IsRefused(string name, string error)
    {
        var form = new AiNewModelForm(Board.FindProvider("GitHub")!) { Name = name };

        Assert.Null(form.Validate(Board));
        Assert.Equal(error, form.Error);
    }
}