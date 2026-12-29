using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cloudive.Native;

namespace Cloudive.Voice;

/// <summary>The microphone the person chose, or whichever the PC uses if that one isn't there. Sound comes from PipeWire, or PulseAudio on an older PC.</summary>
internal sealed class Microphone : IMicrophone
{
    public const string Missing = "Couldn't use the microphone. Check that one is connected, and that it isn't turned off in your sound settings.";

    private readonly string _name;
    private Process? _recorder;

    public event Action<float[]>? Arrived;

    /// <param name="name">What the system knows it by, or empty for the one it uses.</param>
    public Microphone(string name = "") => _name = name;

    /// <summary>The ones that are connected: what the system knows each by, and what it's called.</summary>
    public static IReadOnlyList<(string Name, string Shown)> Connected() => Read(Programs.Ask("pactl", "--format=json", "list", "sources"));

    internal static IReadOnlyList<(string, string)> Read(string? answer)
    {
        try
        {
            return (JsonNode.Parse(answer ?? "[]") as JsonArray ?? []).Select(source => (Name: (string?)source?["name"] ?? "", Shown: (string?)source?["description"] ?? ""))
                // What plays on the PC itself is listed as well.
                .Where(source => source.Name.Length > 0 && !source.Name.EndsWith(".monitor", StringComparison.Ordinal)).Select(source => (source.Name, source.Shown.Length > 0 ? source.Shown : source.Name)).ToList();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>What there is to choose from. One that isn't connected now stays if it's the one that's chosen.</summary>
    internal static List<(string Name, string Shown)> Choices(IReadOnlyList<(string Name, string Shown)> connected, string chosen)
    {
        List<(string, string)> choices = [("", "The one the PC uses"), .. connected];
        if (chosen.Length > 0 && connected.All(source => source.Name != chosen)) choices.Add((chosen, $"{chosen} (not connected)"));
        return choices;
    }

    public void Start()
    {
        var connected = Connected();
        if (connected.Count == 0) throw new MicrophoneException();
        List<string> arguments = ["--raw", "--format=s16le", $"--rate={SpeechSegmenter.SampleRate}", "--channels=1", "--latency-msec=40", "--client-name=Cloudive", "--stream-name=Listening"];
        if (connected.Any(source => source.Name == _name)) arguments.Add($"--device={_name}");
        try { _recorder = Process.Start(Programs.Prepare("parec", [.. arguments])); }
        catch (Win32Exception e) { throw new MicrophoneException(e); }
        _recorder!.BeginErrorReadLine();
        _ = ReadAsync(_recorder.StandardOutput.BaseStream);
    }

    private async Task ReadAsync(Stream sound)
    {
        // 40 ms, of two bytes each.
        var piece = new byte[SpeechSegmenter.SampleRate / 25 * 2];
        try
        {
            while (true)
            {
                await sound.ReadExactlyAsync(piece);
                var samples = new float[piece.Length / 2];
                for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(piece, i * 2) / 32768f;
                Arrived?.Invoke(samples);
            }
        }
        // It was stopped, or unplugged, which whoever listens notices by the silence.
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _recorder, null) is not { } recorder) return;
        try { recorder.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        recorder.Dispose();
    }
}
