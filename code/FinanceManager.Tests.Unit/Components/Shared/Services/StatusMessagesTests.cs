using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace FinanceManager.Tests.Unit.Components.Shared.Services;

[Trait("Category", "Unit")]
public sealed class StatusMessagesTests : IDisposable
{
    private const int _undoTime = 7000;
    private readonly ManualTimeProvider _clock = new();
    private readonly StatusMessages _messages;
    private readonly List<string> _sent = [];

    public StatusMessagesTests() => _messages = new(_clock, NullLogger<StatusMessages>.Instance);

    public void Dispose() => _messages.Dispose();

    private void Delete(string name, Func<Task<string?>>? send = null, Func<Task>? deleted = null) => _messages.Delete(name, name, () =>
    {
        _sent.Add(name);
        return send?.Invoke() ?? Task.FromResult<string?>(null);
    }, deleted);

    private Task PressAsync() => _messages.ActAsync(_messages.Current!);

    [Fact]
    public void Delete_HidesTheRecordAtOnce_AndSendsItWhenUndoIsOver()
    {
        var refreshes = 0;
        Delete("Rent", deleted: () => { refreshes++; return Task.CompletedTask; });

        Assert.True(_messages.IsDeleted("Rent"));
        Assert.Equal("Rent deleted.", _messages.Current?.Text);
        _clock.Advance(_undoTime - 1);
        Assert.Empty(_sent);

        _clock.Advance(1);
        Assert.Equal(["Rent"], _sent);
        Assert.Equal(1, refreshes);
        Assert.Null(_messages.Current);
        Assert.True(_messages.IsDeleted("Rent"));
    }

    [Fact]
    public async Task Undo_BringsTheRecordBack_AndNothingIsSent()
    {
        Delete("Rent");
        var message = _messages.Current!;

        await _messages.ActAsync(message);
        await _messages.ActAsync(message);

        Assert.False(_messages.IsDeleted("Rent"));
        Assert.Equal("Rent is back.", _messages.Current?.Text);
        _clock.Advance(2 * _undoTime);
        Assert.Empty(_sent);
    }

    [Fact]
    public void Problem_ThatWorkedMeanwhile_IsNotToldAnyMore()
    {
        _messages.Show("Moved.", () => Task.CompletedTask);
        _messages.ShowError("Settings not saved.", about: "settings");
        _messages.ShowError("Settings not saved again.", about: "settings");
        _messages.ShowError("Role not saved.", about: "role");
        _messages.Settle("role");

        _messages.Close(_messages.Current!);
        Assert.Equal("Settings not saved again.", _messages.Current?.Text);

        _messages.Settle("settings");
        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task SecondDelete_SendsTheFirst_AndHasItsOwnTime()
    {
        Delete("Rent");
        _clock.Advance(5000);
        Delete("Food");

        Assert.Equal(["Rent"], _sent);
        _clock.Advance(_undoTime - 1);
        Assert.Equal(["Rent"], _sent);
        await PressAsync();
        Assert.True(_messages.IsDeleted("Rent"));
        Assert.False(_messages.IsDeleted("Food"));
        _clock.Advance(_undoTime);
        Assert.Equal(["Rent"], _sent);
    }

    [Fact]
    public void SameRecordTwice_IsSentOnce()
    {
        Delete("Rent");
        Delete("Rent");
        _clock.Advance(_undoTime);
        Delete("Rent");
        _clock.Advance(_undoTime);

        Assert.Equal(["Rent"], _sent);
    }

    [Fact]
    public void Pointing_StopsTheTime()
    {
        Delete("Rent");
        _clock.Advance(6000);
        _messages.Pause();
        _messages.Pause();
        _clock.Advance(60_000);
        Assert.Empty(_sent);
        Assert.Equal(TimeSpan.FromSeconds(6), _messages.Elapsed);

        _messages.Resume();
        _messages.Resume();
        _clock.Advance(999);
        Assert.Empty(_sent);
        _clock.Advance(1);
        Assert.Equal(["Rent"], _sent);
    }

    [Fact]
    public async Task Refused_PutsTheRecordBack_SaysWhy_AndTriesAgainWithoutWaiting()
    {
        var answers = new Queue<string?>(["It is still used.", null]);
        Delete("Rent", () => Task.FromResult(answers.Dequeue()));
        _clock.Advance(_undoTime);

        Assert.False(_messages.IsDeleted("Rent"));
        Assert.Equal(StatusMessageKind.Problem, _messages.Current?.Kind);
        Assert.Equal("Rent was not deleted. It is still used.", _messages.Current?.Text);
        _clock.Advance(60_000);
        Assert.NotNull(_messages.Current);

        await PressAsync();
        Assert.Equal(["Rent", "Rent"], _sent);
        Assert.True(_messages.IsDeleted("Rent"));
        Assert.Null(_messages.Current);
    }

    [Theory]
    [InlineData(null, "Rent was not deleted. The server did not answer.")]
    [InlineData(HttpStatusCode.InternalServerError, "Rent was not deleted. The server could not do it.")]
    [InlineData(HttpStatusCode.NotFound, null)]
    public void FailedRequest_IsTold_UnlessTheRecordIsGone(HttpStatusCode? status, string? expected)
    {
        Delete("Rent", () => throw new HttpRequestException("Failed", null, status));
        _clock.Advance(_undoTime);

        Assert.Equal(expected, _messages.Current?.Text);
        Assert.Equal(expected is null, _messages.IsDeleted("Rent"));
    }

    [Fact]
    public void DeletingARecordAgain_DropsTheEarlierFailureThatStillWaits()
    {
        Delete("Rent", () => Task.FromResult<string?>("No."));
        Delete("Fuel");
        Assert.False(_messages.IsDeleted("Rent"));

        Delete("Rent");
        _clock.Advance(_undoTime);

        Assert.True(_messages.IsDeleted("Rent"));
        Assert.Null(_messages.Current);
    }

    [Fact]
    public void AnErrorThatIsOverWhileItWaitsBehindAnUndo_IsNotTold()
    {
        Delete("Rent");
        var failedCheck = _messages.ShowError("The check failed.", () => Task.CompletedTask);
        _messages.ShowError("Not saved.");

        _messages.Close(failedCheck);

        Assert.Equal("Rent deleted.", _messages.Current?.Text);
        _clock.Advance(_undoTime);
        Assert.Equal("Not saved.", _messages.Current?.Text);
    }

    [Fact]
    public void FailedRefresh_IsNotAFailedDelete()
    {
        Delete("Rent", deleted: () => throw new HttpRequestException());
        _clock.Advance(_undoTime);

        Assert.True(_messages.IsDeleted("Rent"));
        Assert.Null(_messages.Current);
    }

    [Fact]
    public void Error_WaitsUntilUndoIsOver()
    {
        Delete("Rent", () => Task.FromResult<string?>("It is still used."));
        Delete("Food");
        _messages.ShowError("The chart did not load.");
        Assert.Equal("Food deleted.", _messages.Current?.Text);

        _clock.Advance(_undoTime);
        Assert.Equal("Rent was not deleted. It is still used.", _messages.Current?.Text);
        _messages.Close(_messages.Current!);
        Assert.Equal("The chart did not load.", _messages.Current?.Text);
    }

    [Fact]
    public void NewResult_TakesThePlace_AndSendsTheHeldDelete()
    {
        Delete("Rent");
        _messages.Show("Rule saved.");

        Assert.Equal(["Rent"], _sent);
        Assert.Equal("Rule saved.", _messages.Current?.Text);
        _clock.Advance(5000);
        Assert.Null(_messages.Current);
    }

    [Fact]
    public void LeavingThePage_KeepsAHeldDelete_AndEndsWhatThePageOffered()
    {
        Delete("Rent");
        _messages.ShowError("Not saved.", () => Task.CompletedTask);
        _messages.LeavePage();
        Assert.Equal("Rent deleted.", _messages.Current?.Text);
        Assert.Empty(_sent);
        _clock.Advance(_undoTime);
        Assert.Equal(["Rent"], _sent);
        Assert.Null(_messages.Current);

        _messages.Show("Rate removed.", () => Task.CompletedTask);
        _messages.LeavePage();
        Assert.Null(_messages.Current);

        _messages.Show("Rate saved.");
        _messages.LeavePage();
        Assert.Equal("Rate saved.", _messages.Current?.Text);
    }

    [Fact]
    public async Task SendDeletes_WaitsForEveryAnswer_InOrder()
    {
        var first = new TaskCompletionSource<string?>();
        Delete("Rent", () => first.Task);
        Delete("Food");

        var sending = _messages.SendDeletesAsync();
        Assert.False(sending.IsCompleted);
        Assert.Equal(["Rent"], _sent);
        first.SetResult("No.");
        Assert.False(await sending);
        Assert.True(await _messages.SendDeletesAsync());

        Assert.Equal(["Rent", "Food"], _sent);
        Assert.Equal("Rent was not deleted. No.", _messages.Current?.Text);
    }

    [Fact]
    public async Task SendDeletes_GivesUpAfterTheLimit()
    {
        Delete("Rent", () => new TaskCompletionSource<string?>().Task);

        var sending = _messages.SendDeletesAsync(TimeSpan.FromSeconds(5));
        Assert.False(sending.IsCompleted);
        _clock.Advance(5000);

        Assert.False(await sending);
    }

    [Fact]
    public async Task SignOut_AfterTheDeleteWasSent_TellsNothing()
    {
        Delete("Rent");
        await _messages.SendDeletesAsync();
        _messages.EndSession();

        Assert.Equal(["Rent"], _sent);
        Assert.Null(_messages.Current);
        Assert.False(_messages.IsDeleted("Rent"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionEnds_WithAnUnfinishedDelete_TellsItOnceWithoutItsName(bool hasFailed)
    {
        Delete("Rent", () => Task.FromResult<string?>("No."));
        if (hasFailed) await _messages.SendDeletesAsync();
        _messages.EndSession();

        Assert.Equal("You were signed out before your last delete was confirmed. Check that it is gone.", _messages.Current?.Text);
        _clock.Advance(_undoTime);
        Assert.Null(_messages.Current);
        Assert.Equal(hasFailed ? ["Rent"] : [], _sent);
    }

    [Fact]
    public void AnswerAfterTheSessionEnded_IsNotToldAgain()
    {
        var answer = new TaskCompletionSource<string?>();
        Delete("Rent", () => answer.Task);
        _clock.Advance(_undoTime);
        _messages.EndSession();
        _clock.Advance(_undoTime);

        answer.SetResult("No.");

        Assert.Null(_messages.Current);
    }

    [Fact]
    public async Task Notice_WaitsBehindEveryOtherMessage()
    {
        var reloads = 0;
        _messages.Show("Saved.");
        _messages.ShowNotice("New version.", "Reload", () => { reloads++; return Task.CompletedTask; });
        Assert.Equal("Saved.", _messages.Current?.Text);

        _clock.Advance(_undoTime);
        Assert.Equal("New version.", _messages.Current?.Text);
        _clock.Advance(60_000);
        await PressAsync();

        Assert.Equal(1, reloads);
        Assert.Null(_messages.Current);
    }
}