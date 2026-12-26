using FinanceManager.Components.Shared.Models;
using Microsoft.Extensions.Logging;
using System.Net;

namespace FinanceManager.Components.Shared.Services;

/// <summary>
/// The one place that tells the user what happened. A page says what to tell; the status bar in the layout shows one message
/// at a time. It also holds a delete for the time it can be undone, so pages without an undo on the server can offer one:
/// nothing is sent until that time is over. Lives as long as the app, so leaving a page neither loses nor repeats a delete.
/// </summary>
public sealed class StatusMessages(TimeProvider clock, ILogger<StatusMessages> logger) : IDisposable
{
    private readonly HashSet<object> _deleted = [];
    private readonly Queue<StatusMessage> _waitingProblems = [];
    private StatusMessage? _told;
    private StatusMessage? _notice;
    private HeldDelete? _held;
    private Task<bool> _sending = Task.FromResult(true);
    private int _sendingCount;
    // Deletes that failed and were told, but not yet answered.
    private StatusMessage? _failedDelete;
    // Answers for somebody who has signed out are not told to whoever is there now.
    private int _session;

    private ITimer? _timer;
    private long _startedAt;
    private TimeSpan _left;

    /// <summary>Another number means that whoever was signed in is not any more, so nothing of theirs may be sent.</summary>
    public int Session => _session;

    /// <summary>The message changed, or a deleted record disappeared or came back. Pages that hide records listen to this.</summary>
    public event Action? Changed;

    public StatusMessage? Current => _told ?? _notice;

    /// <summary>How much of the current message's time has run out.</summary>
    public TimeSpan Elapsed => Current?.Duration is TimeSpan duration ? duration - TimeLeft : TimeSpan.Zero;

    private TimeSpan TimeLeft => _timer is null ? _left : _left - clock.GetElapsedTime(_startedAt);

    /// <summary>Tells that something worked. With <paramref name="undo"/> the user can take it back while the page is open.</summary>
    public StatusMessage Show(string text, Func<Task>? undo = null) => Tell(undo is null
        ? new(StatusMessageKind.Done, text)
        : new(StatusMessageKind.Undo, text, "Undo", undo) { EndsWithPage = true });

    /// <summary>Tells that something worked and offers what comes next. It stays until it is answered, closed or replaced.</summary>
    public StatusMessage Show(string text, string actionName, Func<Task> action) =>
        Tell(new(StatusMessageKind.Done, text, actionName, action) { EndsWithPage = true });

    /// <summary>
    /// Tells that something failed. With <paramref name="tryAgain"/> it stays until it is answered. It never takes away an Undo:
    /// it waits until that is over.
    /// </summary>
    /// <param name="about">Tells what failed apart from everything else. It replaces the earlier problem about the same.</param>
    public StatusMessage ShowError(string text, Func<Task>? tryAgain = null, object? about = null)
    {
        if (about is not null) KeepWaiting(problem => !about.Equals(problem.About));
        return TellProblem(new(StatusMessageKind.Problem, text, "Try again", tryAgain) { EndsWithPage = tryAgain is not null, About = about });
    }

    /// <summary>What failed before has worked now, or does not matter any more: its problem goes, also when it still waits.</summary>
    public void Settle(object about)
    {
        KeepWaiting(problem => !about.Equals(problem.About));
        if (_told is StatusMessage told && about.Equals(told.About)) Close(told);
    }

    /// <summary>Offers something about the app itself. It shows whenever there is nothing else to tell.</summary>
    public void ShowNotice(string text, string actionName, Func<Task> action)
    {
        if (_notice?.Text == text) return;
        _notice = new(StatusMessageKind.Notice, text, actionName, action);
        Changed?.Invoke();
    }

    /// <summary>
    /// Deletes a record: it counts as deleted at once (see <see cref="IsDeleted"/>) and the server hears of it when Undo is over.
    /// </summary>
    /// <param name="key">Tells the record apart from every other one in the app, for example <c>("rule", rule.Id)</c>.</param>
    /// <param name="name">How the messages call the record; it starts a sentence.</param>
    /// <param name="send">Sends the delete. Returns null when it worked, else a sentence that says why not. It may also throw.</param>
    /// <param name="deleted">Runs once the server has deleted it. The page may be gone by then.</param>
    /// <param name="verb">What the messages call it when it is not a delete, such as "revoke". It has to end in "e".</param>
    public void Delete(object key, string name, Func<Task<string?>> send, Func<Task>? deleted = null, string verb = "delete")
    {
        if (!_deleted.Add(key)) return;
        // Deleted again, so that it failed before is no news any more.
        KeepWaiting(problem => !key.Equals(problem.About));
        Release();
        var delete = new HeldDelete(key, name, verb, send, deleted);
        _held = delete;
        SetTold(new(StatusMessageKind.Undo, $"{name} {verb}d.", "Undo", () =>
        {
            _deleted.Remove(key);
            Show($"{name} is back.");
            return Task.CompletedTask;
        }));
    }

    /// <summary>Whether the user deleted this record. Lists leave it out, also when they still get it from the server.</summary>
    public bool IsDeleted(object key) => _deleted.Contains(key);

    /// <summary>
    /// Sends the delete that is still held and waits for the answer. For what must not run on a record the user has already
    /// deleted, and before the app goes away. Gives up waiting after <paramref name="limit"/>.
    /// </summary>
    /// <returns>False when something is not deleted after all; the user is told already.</returns>
    public async Task<bool> SendDeletesAsync(TimeSpan? limit = null)
    {
        if (_held is null && _sending.IsCompleted) return true;
        if (_held is not null) Close(_told!);
        var sending = _sending;
        if (limit is TimeSpan time) await Task.WhenAny(sending, Task.Delay(time, clock));
        else await sending;
        return sending.IsCompleted && await sending;
    }

    /// <summary>Presses the button of a message.</summary>
    public async Task ActAsync(StatusMessage message)
    {
        if (message != Current || message.Action is null) return;
        // Undo takes the held delete back, so it is not sent here.
        _held = null;
        if (message == _told) Clear();
        else _notice = null;
        await message.Action();
        ShowNext();
        Changed?.Invoke();
    }

    /// <summary>Takes a message away, also one that still waits. Does nothing when it is no longer there.</summary>
    public void Close(StatusMessage message)
    {
        if (message == _notice) _notice = null;
        else if (message == _told)
        {
            Release();
            Clear();
            ShowNext();
        }
        else
        {
            // One that still waits is over before it was told.
            KeepWaiting(problem => problem != message);
            return;
        }

        Changed?.Invoke();
    }

    /// <summary>The user left the page, and with it whatever its buttons worked on. A held delete stays.</summary>
    public void LeavePage()
    {
        KeepWaiting(problem => !problem.EndsWithPage);
        if (_told is { EndsWithPage: true }) Close(_told);
    }

    /// <summary>
    /// The user is signed out: nothing of theirs stays. Without a session a held delete can no longer be sent, so an
    /// unfinished one is told, without its name.
    /// </summary>
    public void EndSession()
    {
        var isUnfinished = _held is not null || _sendingCount > 0 || _failedDelete is not null;
        _session++;
        _held = null;
        _sending = Task.FromResult(true);
        _sendingCount = 0;
        _deleted.Clear();
        _waitingProblems.Clear();
        Clear();
        if (isUnfinished) ShowError("You were signed out before your last delete was confirmed. Check that it is gone.");
        Changed?.Invoke();
    }

    /// <summary>Stops the time of the current message while somebody points at it or has the focus on it.</summary>
    public void Pause()
    {
        if (_timer is null) return;
        _left = TimeLeft;
        StopTimer();
    }

    public void Resume()
    {
        if (_timer is not null || _told?.Duration is null) return;
        StartTimer(_told, _left);
    }

    private StatusMessage Tell(StatusMessage message)
    {
        // The newest result takes the place, so the delete that was held there is final now.
        Release();
        SetTold(message);
        return message;
    }

    private StatusMessage TellProblem(StatusMessage problem)
    {
        if (_told is { Kind: StatusMessageKind.Undo }) _waitingProblems.Enqueue(problem);
        else SetTold(problem);
        return problem;
    }

    private void SetTold(StatusMessage message)
    {
        Clear();
        _told = message;
        if (message.Duration is TimeSpan duration) StartTimer(message, duration);
        Changed?.Invoke();
    }

    private void Clear()
    {
        StopTimer();
        if (_told == _failedDelete) _failedDelete = null;
        _told = null;
        _left = TimeSpan.Zero;
    }

    private void KeepWaiting(Func<StatusMessage, bool> isKept)
    {
        var kept = _waitingProblems.Where(isKept).ToList();
        _waitingProblems.Clear();
        kept.ForEach(_waitingProblems.Enqueue);
    }

    private void ShowNext()
    {
        if (_told is null && _waitingProblems.TryDequeue(out var problem)) SetTold(problem);
    }

    private void StartTimer(StatusMessage message, TimeSpan time)
    {
        _left = time;
        _startedAt = clock.GetTimestamp();
        _timer = clock.CreateTimer(_ => Close(message), null, time > TimeSpan.Zero ? time : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private void StopTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    // One after another, in the order the user deleted them.
    private void Release()
    {
        if (_held is not HeldDelete delete) return;
        _held = null;
        Send(delete);
    }

    private void Send(HeldDelete delete)
    {
        _sendingCount++;
        _sending = SendAsync(delete, _sending.IsCompleted ? Task.FromResult(true) : _sending, _session);
    }

    private async Task<bool> SendAsync(HeldDelete delete, Task<bool> previous, int session)
    {
        var isPreviousDeleted = await previous;
        // Signed out while it was waiting for the one before it.
        if (session != _session) return false;

        var problem = await TrySendAsync(delete);
        if (session != _session) return false;
        _sendingCount--;
        if (problem is null)
        {
            await TellPageAsync(delete);
            return isPreviousDeleted;
        }

        _deleted.Remove(delete.Key);
        _failedDelete = TellProblem(new(StatusMessageKind.Problem, $"{delete.Name} was not {delete.Verb}d. {problem}", "Try again", () =>
        {
            if (_deleted.Add(delete.Key)) Send(delete);
            return Task.CompletedTask;
        })
        { About = delete.Key });
        Changed?.Invoke();
        return false;
    }

    private async Task<string?> TrySendAsync(HeldDelete delete)
    {
        try
        {
            return await delete.Send();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Somebody else was faster; it is gone, which is what the user wanted.
            return null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to delete {Key}", delete.Key);
            return ex is HttpRequestException { StatusCode: null } or TaskCanceledException
                ? "The server did not answer."
                : "The server could not do it.";
        }
    }

    private async Task TellPageAsync(HeldDelete delete)
    {
        if (delete.Deleted is null) return;
        try
        {
            await delete.Deleted();
        }
        catch (Exception ex)
        {
            // The record is gone, so this is not a failed delete.
            logger.LogError(ex, "Failed to refresh after deleting {Key}", delete.Key);
        }
    }

    public void Dispose() => StopTimer();
}