using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using Cloudive.Voice;
using Xunit.Abstractions;

namespace Cloudive.Tests;

/// <summary>
/// Has a Windows voice read commands straight into the listener. Nothing is played or recorded, but it downloads a
/// speech model, so it does nothing unless CLOUDIVE_SPEECH is set to Standard or Best.
/// </summary>
public class SpeechTests(ITestOutputHelper output)
{
    private static readonly string[] Commands =
    [
        "Open Settings and turn on dark mode.", "Scroll down a little.", "Close this window.",
        "Go to the Downloads folder and open the newest file.", "Make the text bigger.",
    ];

    [Fact]
    public async Task Understands_spoken_commands()
    {
        if (!Enum.TryParse<SpeechQuality>(Environment.GetEnvironmentVariable("CLOUDIVE_SPEECH"), out var quality)) return;

        using var voice = new VoiceListener { UseMicrophone = false };
        var heard = new List<string>();
        var stops = 0;
        voice.Heard += heard.Add;
        voice.StopHeard += () => stops++;
        voice.Preparing += output.WriteLine;
        string? failure = null;
        voice.Failed += message => failure = message;
        var listening = false;
        voice.Listening += () => listening = true;
        var starting = voice.StartAsync(quality);
        while (!listening && failure is null) await Task.Delay(5);
        var loaded = starting.IsCompleted;
        voice.Add(Mix(Speak("Open the calculator."), 1, 0.0005f));
        await starting;
        Assert.Null(failure);
        await Until(() => heard.Count > 0);
        output.WriteLine($"Said {(loaded ? "after" : "before")} the model had loaded => {string.Join(" | ", heard)}");
        Assert.Equal(["open", "the", "calculator"], Words(string.Join(" ", heard)));

        // As loud as a headset, then as quiet as a laptop microphone across a desk.
        foreach (var (volume, noise) in new[] { (1f, 0.0005f), (0.08f, 0.0008f) })
            foreach (var command in Commands)
            {
                var before = heard.Count;
                voice.Add(Mix(Speak(command), volume, noise));
                await Until(() => heard.Count > before);
                output.WriteLine($"{command} => {string.Join(" | ", heard.Skip(before))}");
                Assert.Equal(Words(command), Words(string.Join(" ", heard.Skip(before))));
            }

        var commands = heard.Count;
        voice.Add(Mix(Speak("Stop."), 1, 0.0005f));
        await Until(() => stops > 0);
        voice.Add(Mix(Typing(), 1, 0.002f));
        voice.Add(Mix(new float[SpeechSegmenter.SampleRate * 5], 1, 0.03f));
        // Something real afterwards shows that everything before it has been dealt with.
        voice.Add(Mix(Speak("Close this window."), 1, 0.0005f));
        await Until(() => heard.Count > commands);
        Assert.Equal(1, stops);
        Assert.Equal(["close", "this", "window"], Words(string.Join(" ", heard.Skip(commands))));
        Assert.Null(failure);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1200 && !done(); i++) await Task.Delay(50);
        Assert.True(done(), "Nothing was heard.");
    }

    private static string[] Words(string text) =>
        new string(text.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static float[] Speak(string text)
    {
        using var voice = new SpeechSynthesizer();
        using var stream = new MemoryStream();
        voice.SetOutputToAudioStream(stream, new SpeechAudioFormatInfo(SpeechSegmenter.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        voice.Speak(text);
        var bytes = stream.ToArray();
        return Enumerable.Range(0, bytes.Length / 2).Select(i => BitConverter.ToInt16(bytes, i * 2) / 32768f).ToArray();
    }

    /// <summary>Short bursts of noise, about eight a second.</summary>
    private static float[] Typing()
    {
        var random = new Random(2);
        var audio = new float[SpeechSegmenter.SampleRate * 5];
        for (var at = 0; at < audio.Length - 400; at += random.Next(1200, 2800))
            for (var i = 0; i < 400; i++) audio[at + i] = (float)((random.NextDouble() - 0.5) * 0.6 * Math.Exp(-i / 70.0));
        return audio;
    }

    /// <summary>Adds background noise, with a moment of only that on either side.</summary>
    private static float[] Mix(float[] audio, float volume, float noise)
    {
        var random = new Random(1);
        var lead = SpeechSegmenter.SampleRate;
        var mixed = new float[audio.Length + lead * 5 / 2];
        for (var i = 0; i < mixed.Length; i++)
        {
            var at = i - lead;
            mixed[i] = (at >= 0 && at < audio.Length ? audio[at] * volume : 0) + (float)((random.NextDouble() * 2 - 1) * noise * 1.7);
        }
        return mixed;
    }
}
