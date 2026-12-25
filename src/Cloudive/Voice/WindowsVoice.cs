using System.IO;
using NAudio;
using NAudio.Wave;
using Windows.Media.SpeechSynthesis;

namespace Cloudive.Voice;

/// <summary>Talks with the voice chosen in Windows' settings. It's made on this PC, so nothing is sent anywhere.</summary>
internal sealed class WindowsVoice : IVoice
{
    // Not on the main thread, because getting a voice and opening the speakers can each take a moment.
    public Task SayAsync(IReadOnlyList<string> pieces, CancellationToken ct) => Task.Run(async () =>
    {
        using var voice = Open();
        var next = SpeakAsync(voice, pieces[0]);
        try
        {
            for (var i = 0; i < pieces.Count; i++)
            {
                using var sound = await next;
                // Gets the next piece ready during this one, so there's no gap between them.
                if (i + 1 < pieces.Count) next = SpeakAsync(voice, pieces[i + 1]);
                await PlayAsync(sound, ct);
            }
        }
        catch (MmException e) { throw new VoiceException("Couldn't read that out loud. Check that speakers or headphones are connected.", e); }
        finally
        {
            // The voice has to be done with it before it can go.
            await ((Task)next).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }, ct);

    internal static SpeechSynthesizer Open()
    {
        const string None = "Windows has no voice to read with. Add one in Windows' settings, under Time & language, Speech.";
        if (SpeechSynthesizer.AllVoices.Count == 0) throw new VoiceException(None);
        try { return new SpeechSynthesizer(); }
        catch (Exception e) { throw new VoiceException(None, e); }
    }

    /// <summary>Turns words into a WAV file in memory.</summary>
    internal static async Task<Stream> SpeakAsync(SpeechSynthesizer voice, string words) => (await voice.SynthesizeTextToStreamAsync(words)).AsStreamForRead();

    private static async Task PlayAsync(Stream sound, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var wave = new WaveFileReader(sound);
        // Little is handed over ahead of time, so that it goes quiet right away when it's stopped.
        using var speakers = new WaveOutEvent { DesiredLatency = 160 };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        speakers.PlaybackStopped += (_, e) => { if (e.Exception is null) done.TrySetResult(); else done.TrySetException(e.Exception); };
        speakers.Init(wave);
        speakers.Play();
        using var stop = ct.Register(speakers.Stop);
        await done.Task;
        ct.ThrowIfCancellationRequested();
    }
}
