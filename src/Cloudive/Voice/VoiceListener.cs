using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Whisper.net;

namespace Cloudive.Voice;

/// <summary>
/// Listens to the microphone and turns speech into text on this PC. Audio is never sent anywhere, and voice works
/// the same whichever AI is chosen.
/// </summary>
internal sealed partial class VoiceListener : IDisposable
{
    /// <summary>What Whisper tends to come up with when there was only noise.</summary>
    private static readonly string[] Imagined = ["thank you", "thank you very much", "thanks for watching", "thank you for watching", "you", "bye", SpeechModel.Hint.ToLowerInvariant().TrimEnd('.')];

    /// <param name="Finished">False at a short pause, when there may be more to come.</param>
    /// <param name="SameAsPause">Nothing was said since the pause before it.</param>
    /// <param name="Over">What Cloudive was reading out loud at the time, which can be all that was heard.</param>
    private readonly record struct Recording(float[] Audio, bool Finished, bool SameAsPause, string? Over);

    /// <summary>How long the end of what Cloudive read out loud can still be on its way to the microphone.</summary>
    private const int Echo = SpeechSegmenter.SampleRate * 6 / 10;

    private readonly object _audioGate = new();
    private WhisperVadFactory? _detectorFactory;
    private WhisperVadProcessor? _detector;
    private SpeechSegmenter? _segmenter;
    private IMicrophone? _microphone;
    private Channel<Recording>? _recordings;
    private CancellationTokenSource? _cancel;
    private (SpeechQuality Quality, Task Task, CancellationTokenSource Cancel)? _download;
    private string? _saying, _over;
    private int _echo;
    private bool _hearing;
    private volatile bool _arrived;

    public bool Active => _cancel is not null;

    /// <summary>What Cloudive is reading out loud, if anything. The microphone hears that as well, and it isn't the person.</summary>
    public string? Saying
    {
        get => _saying;
        set { lock (_audioGate) _saying = value; }
    }

    // Tests swap these, so that they neither listen nor download anything.
    /// <summary>With none, sound only comes from <see cref="Add"/>.</summary>
    internal Func<IMicrophone>? NewMicrophone { get; init; } = () => new Microphone();
    internal Func<float[], bool>? IsSpeech { get; init; }
    internal Func<SpeechQuality, bool> Installed { get; init; } = SpeechModel.Installed;
    internal Func<SpeechQuality, Action<int>, CancellationToken, Task> Download { get; init; } = SpeechModel.DownloadAsync;
    internal Func<SpeechQuality, CancellationToken, Task<IRecognizer>> Load { get; init; } = async (quality, ct) => await SpeechModel.LoadAsync(quality, ct);
    /// <summary>How long no sound at all may come from the microphone. Even in a silent room, it sends silence.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(2);

    public event Action<string>? Heard;
    public event Action? StopHeard;
    /// <summary>The person started talking while Cloudive was reading out loud. What they said over it isn't sent.</summary>
    public event Action? Interrupted;
    /// <summary>Anything said from now on will be heard.</summary>
    public event Action? Listening;
    public event Action<bool>? SpeakingChanged;
    /// <summary>How loud it is, from 0 to 1, for each piece of audio.</summary>
    public event Action<double>? Level;
    /// <summary>Something worth telling the person that doesn't hold anything up.</summary>
    public event Action<string>? Noted;
    /// <summary>What the person is waiting for while it gets ready.</summary>
    public event Action<string>? Preparing;
    public event Action<string>? Failed;

    /// <summary>Starts listening. The first time, this downloads the speech model.</summary>
    public async Task StartAsync(SpeechQuality quality)
    {
        if (Active) return;
        var cancel = _cancel = new CancellationTokenSource();
        var ct = cancel.Token;
        try
        {
            if (IsSpeech is null)
            {
                SpeechModel.ChooseRuntime(quality);
                _detector ??= await Task.Run(LoadDetector, ct);
            }
            // Without a usable graphics card, the best model would take many seconds to work out each phrase.
            if (quality == SpeechQuality.Best && IsSpeech is null && !SpeechModel.UsesGraphicsCard)
            {
                Noted?.Invoke(SpeechModel.NeedsRestart(quality)
                    ? "Using standard speech recognition for now. Quit and reopen Cloudive to switch to the best."
                    : "Using standard speech recognition, because the best needs a graphics card that supports Vulkan.");
                quality = SpeechQuality.Standard;
            }

            var recordings = Channel.CreateUnbounded<Recording>();
            var installed = Installed(quality);
            if (!installed)
            {
                await DownloadAsync(quality, ct);
                Preparing?.Invoke("Getting speech recognition ready. The first time can take a minute.");
            }
            // People start talking as soon as they've pressed the shortcut, so what they say while the model loads is
            // kept for it. After a download that can take too long for the words to still be wanted.
            else if (!ct.IsCancellationRequested) Listen(recordings, ct);

            var model = await Load(quality, ct);
            if (ct.IsCancellationRequested)
            {
                await model.DisposeAsync();
                return;
            }
            _ = TranscribeAsync(model, recordings.Reader, ct);
            if (!installed) Listen(recordings, ct);
        }
        catch (Exception e)
        {
            // Turned off while it was getting ready, and perhaps on again since.
            if (ct.IsCancellationRequested) return;
            Fail(e switch
            {
                IOException { HResult: SpeechModel.DiskFull } => $"There isn't enough room on this PC for speech recognition. It needs {SpeechModel.Megabytes(quality)} MB.",
                HttpRequestException or TaskCanceledException => "Couldn't download the speech model. Check your internet connection.",
                NAudio.MmException => NoMicrophone,
                _ => $"Couldn't start voice: {e.Message}",
            });
        }
    }

    private const string NoMicrophone = "Couldn't use the microphone. Check that one is connected, and that Windows lets desktop apps use it.";

    /// <summary>Hiding the bar turns voice off, which shouldn't throw away most of a big download, so that carries on.</summary>
    private async Task DownloadAsync(SpeechQuality quality, CancellationToken ct)
    {
        // Unless the other one is wanted now.
        if (_download is { Task.IsCompleted: false } other && (other.Quality != quality || other.Cancel.IsCancellationRequested))
        {
            other.Cancel.Cancel();
            await ((Task)other.Task.WaitAsync(ct)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            ct.ThrowIfCancellationRequested();
        }
        var about = $"Downloading speech recognition ({SpeechModel.Megabytes(quality)} MB). This happens once.";
        Preparing?.Invoke(about);
        if (_download is not { Task.IsCompleted: false } running)
        {
            var cancel = new CancellationTokenSource();
            _download = running = (quality, Download(quality, percent => { if (Active && !cancel.IsCancellationRequested) Preparing?.Invoke($"{about} {percent}%"); }, cancel.Token), cancel);
        }
        await running.Task.WaitAsync(ct);
    }

    private void Listen(Channel<Recording> recordings, CancellationToken ct)
    {
        _recordings = recordings;
        lock (_audioGate)
        {
            _detector?.ResetState();
            var detector = _detector;
            _segmenter = new SpeechSegmenter(IsSpeech ?? (frame => detector!.DetectSpeechNoReset(frame).Any()));
            _segmenter.Paused += audio => recordings.Writer.TryWrite(new Recording(audio, false, false, _over));
            _segmenter.Phrase += (audio, same) => recordings.Writer.TryWrite(new Recording(audio, true, same, _over));
            (_over, _hearing) = (null, false);
        }
        if (NewMicrophone is not null)
        {
            OpenMicrophone();
            _ = WatchAsync(ct);
        }
        Listening?.Invoke();
    }

    private void OpenMicrophone()
    {
        var microphone = _microphone = NewMicrophone!();
        // One that has been let go can still be handing over its last piece.
        microphone.Arrived += samples =>
        {
            if (_microphone != microphone) return;
            _arrived = true;
            Add(samples);
        };
        microphone.Start();
    }

    /// <summary>Goes on with whichever microphone is chosen now, if it's listening.</summary>
    public void SwitchMicrophone()
    {
        if (_microphone is null) return;
        CloseMicrophone();
        // Tried again in a moment by what watches over it.
        try { OpenMicrophone(); }
        catch (NAudio.MmException) { }
    }

    private void CloseMicrophone() => Interlocked.Exchange(ref _microphone, null)?.Dispose();

    /// <summary>
    /// When the microphone is unplugged, the sound can just stop coming, and it would look as if it was still listening.
    /// So this notices, and goes on with whichever one Windows uses instead.
    /// </summary>
    private async Task WatchAsync(CancellationToken ct)
    {
        var tries = 0;
        while (true)
        {
            _arrived = false;
            await Task.Delay(Patience, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (ct.IsCancellationRequested) return;
            if (_arrived)
            {
                tries = 0;
                continue;
            }
            // Windows can need a moment to switch.
            if (++tries > 2)
            {
                Fail("The microphone stopped working. Check that it's connected, then turn it on again here.");
                return;
            }
            CloseMicrophone();
            try { OpenMicrophone(); }
            catch (NAudio.MmException) { }
        }
    }

    public void Stop()
    {
        var cancel = Interlocked.Exchange(ref _cancel, null);
        if (cancel is null) return;
        cancel.Cancel();
        _recordings?.Writer.TryComplete();
        CloseMicrophone();
        SpeakingChanged?.Invoke(false);
    }

    private void Fail(string message)
    {
        Stop();
        Failed?.Invoke(message);
    }

    private WhisperVadProcessor LoadDetector()
    {
        using var source = typeof(VoiceListener).Assembly.GetManifestResourceStream("silero-vad.bin")!;
        _detectorFactory = WhisperVadFactory.FromStream(source);
        // The segmenter decides what counts as a pause, so the detector should report on each frame as it is.
        return _detectorFactory.CreateBuilder().WithThreads(1).WithUseGpu(false)
            .WithMinSpeechDuration(TimeSpan.Zero).WithMinSilenceDuration(TimeSpan.Zero).WithSpeechPadding(TimeSpan.Zero).Build();
    }

    internal void Add(ReadOnlySpan<float> samples)
    {
        // The microphone can still be handing over its last piece while this is being stopped or disposed.
        lock (_audioGate)
        {
            if (!Active || _segmenter is not { } segmenter) return;
            if (_saying is not null) (_over, _echo) = (_saying, Echo);
            else if (_over is not null && !segmenter.Speaking && (_echo -= samples.Length) <= 0) _over = null;
            segmenter.Add(samples);
            // While Cloudive reads, that's most likely who is talking.
            var hearing = segmenter.Speaking && _over is null;
            if (hearing != _hearing) SpeakingChanged?.Invoke(_hearing = hearing);
            Level?.Invoke(Loudness(samples));
        }
    }

    /// <summary>From 0 for a quiet room to 1 for speaking up, evenly spaced to the ear.</summary>
    internal static double Loudness(ReadOnlySpan<float> samples)
    {
        var sum = 0.0;
        foreach (var s in samples) sum += s * s;
        return samples.Length == 0 || sum == 0 ? 0 : Math.Clamp((10 * Math.Log10(sum / samples.Length) + 50) / 35, 0, 1);
    }

    private async Task TranscribeAsync(IRecognizer model, ChannelReader<Recording> recordings, CancellationToken ct)
    {
        try
        {
            // Starting at the pause means the text is usually ready by the time the phrase is known to be over.
            string? early = null;
            var (stopped, interrupted) = (false, false);
            await foreach (var recording in recordings.ReadAllAsync(ct))
            {
                // Something newer has arrived, and it includes this.
                if (!recording.Finished && recordings.TryPeek(out _))
                {
                    early = null;
                    continue;
                }
                var text = recording.SameAsPause && early is not null ? early : Clean(await model.TranscribeAsync(recording.Audio, ct));
                var stop = Spoken.IsStop(text);
                if (recording.Over is { } over && !stop && TalkingOver.IsPerson(text, over))
                {
                    stop = Spoken.IsStop(TalkingOver.Without(text, over));
                    if (!stop && !interrupted) Interrupted?.Invoke();
                    interrupted = true;
                }
                if (!recording.Finished)
                {
                    early = text;
                    if (!stop) continue;
                    stopped = true;
                    StopHeard?.Invoke();
                    continue;
                }

                if (stop)
                {
                    if (!stopped) StopHeard?.Invoke();
                }
                // Some of what was heard over its own voice may be that voice, misheard. That mustn't become a task.
                else if (text.Length > 0 && recording.Over is null) Heard?.Invoke(text);
                (early, stopped, interrupted) = (null, false, false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { if (!ct.IsCancellationRequested) Fail($"Speech recognition stopped: {e.Message}"); }
        // Gives the graphics card its memory back.
        finally { await model.DisposeAsync(); }
    }

    /// <summary>Removes what nobody said, such as "[BLANK_AUDIO]" or "(keyboard clicking)".</summary>
    internal static string Clean(string text)
    {
        var words = SoundNote().Replace(text, " ").Trim();
        return words.Any(char.IsLetterOrDigit) && !Imagined.Contains(Spoken.Plain(words)) ? words : "";
    }

    public void Dispose()
    {
        Stop();
        lock (_audioGate)
        {
            _detector?.Dispose();
            _detectorFactory?.Dispose();
        }
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|♪")]
    private static partial Regex SoundNote();
}
