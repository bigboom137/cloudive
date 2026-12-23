using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using NAudio.Wave;
using Whisper.net;

namespace Cloudive.Voice;

/// <summary>
/// Listens to the microphone and turns speech into text on this PC. Audio is never sent anywhere, and voice works
/// the same whichever AI is chosen.
/// </summary>
internal sealed partial class VoiceListener : IDisposable
{
    private static readonly string[] StopWords = ["stop", "stop it", "cancel", "never mind", "nevermind"];
    /// <summary>What Whisper tends to come up with when there was only noise.</summary>
    private static readonly string[] Imagined = ["thank you", "thank you very much", "thanks for watching", "thank you for watching", "you", "bye", SpeechModel.Hint.ToLowerInvariant().TrimEnd('.')];

    /// <param name="Finished">False at a short pause, when there may be more to come.</param>
    /// <param name="SameAsPause">Nothing was said since the pause before it.</param>
    private readonly record struct Recording(float[] Audio, bool Finished, bool SameAsPause);

    private readonly object _audioGate = new();
    private WhisperVadFactory? _detectorFactory;
    private WhisperVadProcessor? _detector;
    private SpeechSegmenter? _segmenter;
    private WaveInEvent? _microphone;
    private Channel<Recording>? _recordings;
    private CancellationTokenSource? _cancel;
    private (SpeechQuality Quality, Task Task)? _download;

    public bool Active => _cancel is not null;
    /// <summary>Tests turn this off and call <see cref="Add"/> themselves.</summary>
    internal bool UseMicrophone { get; init; } = true;

    public event Action<string>? Heard;
    public event Action? StopHeard;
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
            SpeechModel.ChooseRuntime(quality);
            _detector ??= await Task.Run(LoadDetector, ct);
            // Without a usable graphics card, the best model would take many seconds to work out each phrase.
            if (quality == SpeechQuality.Best && !SpeechModel.UsesGraphicsCard)
            {
                Noted?.Invoke(SpeechModel.NeedsRestart(quality)
                    ? "Using standard speech recognition for now. Quit and reopen Cloudive to switch to the best."
                    : "Using standard speech recognition, because the best needs a graphics card that supports Vulkan.");
                quality = SpeechQuality.Standard;
            }

            var recordings = Channel.CreateUnbounded<Recording>();
            var installed = SpeechModel.Installed(quality);
            if (!installed)
            {
                await DownloadAsync(quality, ct);
                Preparing?.Invoke("Getting speech recognition ready. The first time can take a minute.");
            }
            // People start talking as soon as they've pressed the shortcut, so what they say while the model loads is
            // kept for it. After a download that can take too long for the words to still be wanted.
            else if (!ct.IsCancellationRequested) Listen(recordings);

            var model = await SpeechModel.LoadAsync(quality, ct);
            if (ct.IsCancellationRequested)
            {
                await model.DisposeAsync();
                return;
            }
            _ = TranscribeAsync(model, recordings.Reader, ct);
            if (!installed) Listen(recordings);
        }
        catch (Exception e)
        {
            // Turned off while it was getting ready, and perhaps on again since.
            if (ct.IsCancellationRequested) return;
            Fail(e switch
            {
                HttpRequestException or TaskCanceledException => "Couldn't download the speech model. Check your internet connection.",
                NAudio.MmException => "Couldn't use the microphone. Check that one is connected, and that Windows lets desktop apps use it.",
                _ => $"Couldn't start voice: {e.Message}",
            });
        }
    }

    /// <summary>Hiding the bar turns voice off, which shouldn't throw away most of a big download, so that carries on.</summary>
    private async Task DownloadAsync(SpeechQuality quality, CancellationToken ct)
    {
        var about = $"Downloading speech recognition ({SpeechModel.Megabytes(quality)} MB). This happens once.";
        Preparing?.Invoke(about);
        if (_download is not { Task.IsCompleted: false } running || running.Quality != quality)
            _download = running = (quality, SpeechModel.DownloadAsync(quality, percent => { if (Active) Preparing?.Invoke($"{about} {percent}%"); }, CancellationToken.None));
        await running.Task.WaitAsync(ct);
    }

    private void Listen(Channel<Recording> recordings)
    {
        _recordings = recordings;
        lock (_audioGate)
        {
            var detector = _detector!;
            detector.ResetState();
            _segmenter = new SpeechSegmenter(frame => detector.DetectSpeechNoReset(frame).Any());
            _segmenter.Paused += audio => recordings.Writer.TryWrite(new Recording(audio, false, false));
            _segmenter.Phrase += (audio, same) => recordings.Writer.TryWrite(new Recording(audio, true, same));
        }
        if (UseMicrophone)
        {
            // -1 is whichever microphone Windows is set to use.
            _microphone = new WaveInEvent { DeviceNumber = -1, WaveFormat = new WaveFormat(SpeechSegmenter.SampleRate, 16, 1), BufferMilliseconds = 40 };
            _microphone.DataAvailable += OnAudio;
            _microphone.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null) Fail("The microphone stopped working.");
            };
            _microphone.StartRecording();
        }
        Listening?.Invoke();
    }

    public void Stop()
    {
        var cancel = Interlocked.Exchange(ref _cancel, null);
        if (cancel is null) return;
        cancel.Cancel();
        _recordings?.Writer.TryComplete();
        if (_microphone is { } microphone)
        {
            _microphone = null;
            microphone.DataAvailable -= OnAudio;
            microphone.StopRecording();
            microphone.Dispose();
        }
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

    private void OnAudio(object? sender, WaveInEventArgs e)
    {
        var samples = new float[e.BytesRecorded / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
        Add(samples);
    }

    internal void Add(ReadOnlySpan<float> samples)
    {
        // The microphone can still be handing over its last piece while this is being stopped or disposed.
        lock (_audioGate)
        {
            if (!Active || _segmenter is not { } segmenter) return;
            var before = segmenter.Speaking;
            segmenter.Add(samples);
            if (segmenter.Speaking != before) SpeakingChanged?.Invoke(segmenter.Speaking);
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

    private async Task TranscribeAsync(SpeechModel model, ChannelReader<Recording> recordings, CancellationToken ct)
    {
        try
        {
            // Starting at the pause means the text is usually ready by the time the phrase is known to be over.
            string? early = null;
            var stopped = false;
            await foreach (var recording in recordings.ReadAllAsync(ct))
            {
                // Something newer has arrived, and it includes this.
                if (!recording.Finished && recordings.TryPeek(out _))
                {
                    early = null;
                    continue;
                }
                var text = recording.SameAsPause && early is not null ? early : Clean(await model.TranscribeAsync(recording.Audio, ct));
                if (!recording.Finished)
                {
                    early = text;
                    if (!IsStop(text)) continue;
                    stopped = true;
                    StopHeard?.Invoke();
                    continue;
                }

                if (IsStop(text))
                {
                    if (!stopped) StopHeard?.Invoke();
                }
                else if (text.Length > 0) Heard?.Invoke(text);
                (early, stopped) = (null, false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { if (!ct.IsCancellationRequested) Fail($"Speech recognition stopped: {e.Message}"); }
        // Gives the graphics card its memory back.
        finally { await model.DisposeAsync(); }
    }

    internal static bool IsStop(string text) => StopWords.Contains(Plain(text));

    private static string Plain(string text) => text.Trim().TrimEnd('.', '!', ',').ToLowerInvariant();

    /// <summary>Removes what nobody said, such as "[BLANK_AUDIO]" or "(keyboard clicking)".</summary>
    internal static string Clean(string text)
    {
        var words = SoundNote().Replace(text, " ").Trim();
        return words.Any(char.IsLetterOrDigit) && !Imagined.Contains(Plain(words)) ? words : "";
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
