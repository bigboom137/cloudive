namespace Cloudive.Agent;

/// <summary>
/// What was asked and answered on this PC. Everything here has to be called on the UI thread, and none of it makes that
/// thread wait for the disk: files are read and written elsewhere, one thing after another.
/// </summary>
/// <param name="days">How long to keep things. 0 doesn't keep them at all.</param>
internal sealed class History(string folder, Func<int> days, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.Now);
    private readonly ChatLog _log = new(folder, clock ?? (() => DateTimeOffset.Now), () => TimeSpan.FromDays(Math.Clamp(days(), 1, 36_500)));
    private Task _work = Task.CompletedTask;
    private bool _recap;
    /// <summary>When something was last said, or looked at, while nothing was to be kept. What came before that never gets saved.</summary>
    private DateTimeOffset _savesFrom;

    /// <summary>What's going on now. Empty until the person asks for something.</summary>
    public Chat Current { get; private set; } = new();
    public bool Keeps => days() > 0;

    public event Action? Changed;
    /// <summary>The person deleted one, or everything if there's none given. Also says whether that was what's going on now.</summary>
    public event Action<Chat?, bool>? Deleted;

    /// <param name="picture">Whether a picture went with it. The picture itself isn't kept.</param>
    public void Add(From from, string text, bool picture = false)
    {
        // An answer to something that was deleted in the meantime, or that came just after a new task was started.
        if (from != From.Person && Current.Turns.Count == 0) return;
        _log.Trim(Current);
        Current.Turns.Add(new Turn(from, text, _now(), Picture: picture ? [] : null));
        if (!Keeps)
        {
            _savesFrom = _now();
            return;
        }
        var copy = Copy(Current);
        copy.Turns.RemoveAll(turn => turn.At <= _savesFrom);
        Queue(() => { _log.Save(copy); return true; }, false);
        Changed?.Invoke();
    }

    /// <summary>The AI has forgotten what was said, so what comes next is something else.</summary>
    public void Begin()
    {
        (Current, _recap) = (new Chat(), false);
        Tidy();
    }

    /// <summary>What comes next is about this, though the AI wasn't there for it.</summary>
    public void GoOn(Chat chat) => (Current, _recap) = (Copy(chat), true);

    /// <summary>What to tell the AI: the message, after what was said before if it can't remember that.</summary>
    public string Frame(string message)
    {
        if (!_recap || Current.Turns.Count == 0) return message;
        _recap = false;
        return $"(We talked before, but you can't see that any more. This is what was said:)\n\n{Current.Recap()}\n\n(And now:)\n\n{message}";
    }

    /// <summary>Throws away what's too old, or all of it if nothing is to be kept.</summary>
    public void Tidy()
    {
        if (!Keeps) _savesFrom = _now();
        _ = AllAsync();
        Changed?.Invoke();
    }

    /// <summary>Everything that's saved, the latest first.</summary>
    public Task<List<Chat>> AllAsync()
    {
        var keeps = Keeps;
        return Queue<List<Chat>>(() =>
        {
            if (keeps) return _log.All();
            _log.Clear();
            return [];
        }, []);
    }

    public void Delete(Chat chat)
    {
        // Otherwise its next answer would bring it back.
        var current = chat.Id == Current.Id;
        if (current) (Current, _recap) = (new Chat(), false);
        Queue(() => { _log.Delete(chat); return true; }, false);
        Deleted?.Invoke(chat, current);
        Changed?.Invoke();
    }

    public void Clear()
    {
        (Current, _recap) = (new Chat(), false);
        Queue(() => { _log.Clear(); return true; }, false);
        Deleted?.Invoke(null, true);
        Changed?.Invoke();
    }

    /// <summary>Gives what's still being saved a moment to finish.</summary>
    public void Finish() => _work.Wait(TimeSpan.FromSeconds(2));

    /// <summary>Whether every word of the search is somewhere in it.</summary>
    public static bool Matches(Chat chat, string search) => search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .All(word => chat.Turns.Any(turn => turn.Text.Contains(word, StringComparison.CurrentCultureIgnoreCase)));

    // It can be added to here while it's being written out there.
    private static Chat Copy(Chat chat) => new() { Id = chat.Id, Turns = [.. chat.Turns] };

    private Task<T> Queue<T>(Func<T> work, T otherwise)
    {
        var next = _work.ContinueWith(_ =>
        {
            try { return work(); }
            // Such as a full disk. It mustn't get in the way of the task itself.
            catch (Exception) { return otherwise; }
        }, TaskScheduler.Default);
        _work = next;
        return next;
    }
}
