using Cloudive.Agent;

namespace Cloudive.Voice;

/// <summary>When answers are read out loud by themselves.</summary>
public enum ReadAloud { Never, WhenSpoken, Always }

/// <summary>Something that can talk. Tests swap in a fake, which makes no sound.</summary>
internal interface IVoice
{
    /// <summary>Says these one after the other, and is done once it has, or once it has gone quiet after being cancelled.</summary>
    /// <exception cref="VoiceException">It can't.</exception>
    Task SayAsync(IReadOnlyList<string> pieces, CancellationToken ct);
}

/// <summary>Something went wrong that the person can be told about as it is.</summary>
internal sealed class VoiceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Reads answers out loud, one at a time. Everything here has to be called on the main thread, and calls back on it.</summary>
internal sealed class Reader(IVoice voice)
{
    private CancellationTokenSource? _cancel;

    /// <summary>What it's reading, in the words it says it in. Null when it's quiet.</summary>
    public string? Saying { get; private set; }

    public event Action? Changed;
    public event Action<string>? Failed;

    /// <summary>Reads an answer, in place of whatever it was reading before.</summary>
    public async Task ReadAsync(string answer)
    {
        Stop();
        var pieces = AnswerText.Aloud(answer);
        if (pieces.Count == 0) return;
        var cancel = _cancel = new CancellationTokenSource();
        Saying = string.Join(" ", pieces);
        Changed?.Invoke();
        string? problem = null;
        try { await voice.SayAsync(pieces, cancel.Token); }
        catch (Exception e) { problem = e is VoiceException ? e.Message : "Couldn't read that out loud."; }
        // Stopped in the meantime, and perhaps reading something else since.
        if (_cancel != cancel) return;
        Stop();
        if (problem is not null) Failed?.Invoke(problem);
    }

    public void Stop()
    {
        if (_cancel is not { } cancel) return;
        (_cancel, Saying) = (null, null);
        cancel.Cancel();
        Changed?.Invoke();
    }
}
