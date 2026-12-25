using System.IO;
using System.Net.Http;
using Microsoft.Win32;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;

namespace Cloudive.Voice;

public enum SpeechQuality { Standard, Best }

/// <summary>Turns recorded speech into text. Tests swap in a fake.</summary>
internal interface IRecognizer : IAsyncDisposable
{
    Task<string> TranscribeAsync(float[] audio, CancellationToken ct);
}

/// <summary>Turns recorded speech into text on this PC, using Whisper.</summary>
internal sealed class SpeechModel : IRecognizer
{
    /// <summary>What Windows says when a file can't get any bigger.</summary>
    internal const int DiskFull = unchecked((int)0x80070070);
    /// <summary>How long a download may go without anything arriving.</summary>
    private static readonly TimeSpan Stalled = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Whisper spells what it has heard of, so mentioning some apps stops it writing "Spatify" or "blue tooth". It
    /// can repeat this when there was only noise, so there is nothing in it that could be carried out. The standard
    /// model sometimes gets stuck repeating itself when given it, so only the best one is.
    /// </summary>
    internal const string Hint = "Chrome, Spotify, Discord, YouTube, Gmail, Excel, File Explorer, Bluetooth, tab.";

    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cloudive");

    private readonly WhisperFactory _factory;
    private readonly WhisperProcessor? _reused;

    private SpeechModel(string path, SpeechQuality quality)
    {
        var best = quality == SpeechQuality.Best;
        _factory = WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = best });
        if (!best) return;
        _reused = Configure().WithPrompt(Hint).Build();
    }

    /// <summary>What suits this PC: the best model takes many seconds a phrase without a good graphics card.</summary>
    public static SpeechQuality Suggested => GraphicsMemory() >= 4L << 30 ? SpeechQuality.Best : SpeechQuality.Standard;

    public static int Megabytes(SpeechQuality quality) => quality == SpeechQuality.Best ? 574 : 190;
    public static bool Installed(SpeechQuality quality) => IsWhole(PathOf(quality), Megabytes(quality));

    private static string PathOf(SpeechQuality quality) =>
        Path.Combine(Folder, quality == SpeechQuality.Best ? "whisper-large-v3-turbo-q5_0.bin" : "whisper-small-q5_1.bin");

    /// <summary>
    /// Picks which build of Whisper to use, which can only be done once, before anything else here. The one that
    /// uses the graphics card is left alone unless it's needed, so that a faulty driver can't get in the way.
    /// </summary>
    public static void ChooseRuntime(SpeechQuality quality)
    {
        if (RuntimeOptions.LoadedLibrary is null)
            RuntimeOptions.RuntimeLibraryOrder = quality == SpeechQuality.Best ? [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu] : [RuntimeLibrary.Cpu];
    }

    /// <summary>Whether the other model was used first, so that this one has to wait for a restart.</summary>
    public static bool NeedsRestart(SpeechQuality quality) =>
        quality == SpeechQuality.Best && RuntimeOptions.LoadedLibrary is not null && !RuntimeOptions.RuntimeLibraryOrder.Contains(RuntimeLibrary.Vulkan);

    /// <summary>Whether the graphics card can be used. Only known once something has been loaded.</summary>
    public static bool UsesGraphicsCard => RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan;

    /// <summary>Loads the model and runs it once, because the first run on a graphics card can take half a minute.</summary>
    public static async Task<SpeechModel> LoadAsync(SpeechQuality quality, CancellationToken ct)
    {
        var model = await Task.Run(() => new SpeechModel(PathOf(quality), quality), ct);
        try
        {
            await model.TranscribeAsync(new float[SpeechSegmenter.SampleRate], ct);
            return model;
        }
        catch
        {
            await model.DisposeAsync();
            throw;
        }
    }

    public async Task<string> TranscribeAsync(float[] audio, CancellationToken ct)
    {
        // Whisper pads everything to 30 seconds. Commands are short, so on the processor, skipping most of the
        // padding makes it several times quicker. A graphics card gets through it all either way.
        var processor = _reused ?? Configure()
            .WithAudioContextSize(Math.Clamp(audio.Length / (SpeechSegmenter.SampleRate / 50) + 128, 384, 1500))
            .Build();
        try
        {
            var parts = new List<string>();
            await foreach (var segment in processor.ProcessAsync(audio, ct)) parts.Add(segment.Text);
            return string.Concat(parts);
        }
        finally
        {
            if (processor != _reused) await processor.DisposeAsync();
        }
    }

    /// <summary>Working out the language takes a whole extra pass, so it's taken to be the one Windows is set to.</summary>
    private WhisperProcessorBuilder Configure()
    {
        var language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return _factory.CreateBuilder()
            .WithLanguage(WhisperFactory.GetSupportedLanguages().Contains(language) ? language : "auto")
            .WithNoContext()
            .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8));
    }

    /// <summary>Downloads the model, reporting how much of it has arrived as a percentage.</summary>
    public static async Task DownloadAsync(SpeechQuality quality, Action<int> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        await using var source = quality == SpeechQuality.Best
            ? await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.LargeV3Turbo, QuantizationType.Q5_0, ct)
            : await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.Small, QuantizationType.Q5_1, ct);
        await SaveAsync(source, PathOf(quality), Megabytes(quality), progress, ct);
        // What versions before 0.1.2 used.
        File.Delete(Path.Combine(Folder, "whisper-base-q5_1.bin"));
    }

    /// <exception cref="HttpRequestException">It didn't all arrive, or it was something else.</exception>
    /// <exception cref="IOException">There's no room for it.</exception>
    internal static async Task SaveAsync(Stream source, string path, int megabytes, Action<int> progress, CancellationToken ct)
    {
        var partial = path + ".part";
        try
        {
            await using (var file = File.Create(partial))
            {
                // Takes up the room right away, so that a lack of it doesn't only show at the end.
                file.SetLength(megabytes * 1_000_000L);
                var buffer = new byte[1 << 20];
                var (done, shown) = (0L, 0);
                using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
                while (true)
                {
                    int read;
                    stalled.CancelAfter(Stalled);
                    try { read = await source.ReadAsync(buffer, stalled.Token); }
                    catch (Exception e) when (e is IOException || e is OperationCanceledException && !ct.IsCancellationRequested) { throw new HttpRequestException("The download stopped.", e); }
                    if (read == 0) break;
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    var percent = (int)Math.Min(99, done / 10_000 / megabytes);
                    if (percent > shown) progress(shown = percent);
                }
                file.SetLength(done);
            }
            // Some networks answer with a sign-in page instead.
            if (!IsWhole(partial, megabytes)) throw new HttpRequestException("That wasn't a speech model.");
            File.Move(partial, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(partial); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Whether a file can be a model: about as big as it should be, and starting the way they do.</summary>
    internal static bool IsWhole(string path, int megabytes)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = new byte[4];
            return file.Length > megabytes * 950_000L && file.Read(start) == 4 && start.AsSpan().SequenceEqual("lmgg"u8);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        // It's there, but something else has it open.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private static long GraphicsMemory()
    {
        try
        {
            using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            return (adapters?.GetSubKeyNames() ?? []).Where(name => name.All(char.IsDigit)).Max(name =>
            {
                using var adapter = adapters!.OpenSubKey(name);
                return adapter?.GetValue("HardwareInformation.qwMemorySize") is long bytes ? bytes : 0;
            });
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or InvalidOperationException) { return 0; }
    }

    public async ValueTask DisposeAsync()
    {
        if (_reused is not null) await _reused.DisposeAsync();
        _factory.Dispose();
    }
}
