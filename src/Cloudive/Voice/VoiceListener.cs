using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.Ggml;

namespace Cloudive.Voice;

/// <summary>
/// Listens to the microphone and turns speech into text on this PC, using Whisper. Audio is never sent anywhere,
/// and voice works the same whichever AI is chosen.
/// </summary>
internal sealed partial class VoiceListener : IDisposable
{
    private static string ModelPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cloudive", "whisper-base-q5_1.bin");

    private readonly SpeechSegmenter _segmenter = new();
    private WaveInEvent? _microphone;
    private WhisperFactory? _factory;
    private Channel<float[]>? _phrases;
    private CancellationTokenSource? _cancel;

    public static bool ModelInstalled => File.Exists(ModelPath);
    public bool Active => _cancel is not null;

    public event Action<string>? Heard;
    public event Action<bool>? SpeakingChanged;
    public event Action<string>? Failed;

    /// <summary>Starts listening. The first time, this downloads the speech model (about 60 MB).</summary>
    public async Task StartAsync()
    {
        if (Active) return;
        var cancel = _cancel = new CancellationTokenSource();
        try
        {
            if (!ModelInstalled) await DownloadAsync(cancel.Token);
            _factory ??= await Task.Run(() => WhisperFactory.FromPath(ModelPath), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();

            var phrases = _phrases = Channel.CreateUnbounded<float[]>();
            _segmenter.Reset();
            _segmenter.Phrase += OnPhrase;
            _microphone = new WaveInEvent { WaveFormat = new WaveFormat(SpeechSegmenter.SampleRate, 16, 1), BufferMilliseconds = 40 };
            _microphone.DataAvailable += OnAudio;
            _microphone.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null) Fail("The microphone stopped working.");
            };
            _microphone.StartRecording();
            _ = TranscribeAsync(phrases.Reader, cancel.Token);
        }
        catch (Exception e)
        {
            Stop();
            if (e is OperationCanceledException && cancel.IsCancellationRequested) return;
            Failed?.Invoke(e switch
            {
                HttpRequestException or TaskCanceledException => "Couldn't download the speech model. Check your internet connection.",
                NAudio.MmException => "Couldn't use the microphone. Check that one is connected, and that Windows lets desktop apps use it.",
                _ => $"Couldn't start voice: {e.Message}",
            });
        }
    }

    public void Stop()
    {
        var cancel = Interlocked.Exchange(ref _cancel, null);
        if (cancel is null) return;
        cancel.Cancel();
        _segmenter.Phrase -= OnPhrase;
        _phrases?.Writer.TryComplete();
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

    private void OnPhrase(float[] audio) => _phrases?.Writer.TryWrite(audio);

    private void OnAudio(object? sender, WaveInEventArgs e)
    {
        var samples = new float[e.BytesRecorded / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
        var before = _segmenter.Speaking;
        _segmenter.Add(samples);
        if (_segmenter.Speaking != before) SpeakingChanged?.Invoke(_segmenter.Speaking);
    }

    private async Task TranscribeAsync(ChannelReader<float[]> phrases, CancellationToken ct)
    {
        try
        {
            await foreach (var audio in phrases.ReadAllAsync(ct))
            {
                using var processor = CreateProcessor(_factory!, audio.Length);
                var parts = new List<string>();
                await foreach (var segment in processor.ProcessAsync(audio, ct)) parts.Add(segment.Text);
                if (Clean(string.Concat(parts)) is { Length: > 0 } text) Heard?.Invoke(text);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { Fail($"Speech recognition stopped: {e.Message}"); }
    }

    /// <summary>
    /// Whisper pads everything to 30 seconds and spends a whole pass working out the language. Commands are short and
    /// in the language Windows is set to, so skipping both makes it several times quicker.
    /// </summary>
    internal static WhisperProcessor CreateProcessor(WhisperFactory factory, int samples)
    {
        var language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        var context = Math.Clamp(samples / (SpeechSegmenter.SampleRate / 50) + 128, 384, 1500);
        return factory.CreateBuilder()
            .WithLanguage(WhisperFactory.GetSupportedLanguages().Contains(language) ? language : "auto")
            .WithAudioContextSize(context)
            .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8))
            .Build();
    }

    /// <summary>Removes Whisper's notes about sounds, such as "[BLANK_AUDIO]" or "(keyboard clicking)".</summary>
    internal static string Clean(string text)
    {
        var words = SoundNote().Replace(text, " ").Trim();
        return words.Any(char.IsLetterOrDigit) ? words : "";
    }

    private static async Task DownloadAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        var partial = ModelPath + ".part";
        await using (var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.Base, QuantizationType.Q5_1, ct))
        await using (var file = File.Create(partial))
        {
            await source.CopyToAsync(file, ct);
        }
        File.Move(partial, ModelPath, overwrite: true);
    }

    public void Dispose()
    {
        Stop();
        _factory?.Dispose();
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|♪")]
    private static partial Regex SoundNote();
}
