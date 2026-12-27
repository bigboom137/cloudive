using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using Cloudive.Voice;
using NAudio.Wave;
using Windows.Media.SpeechSynthesis;

namespace Cloudive.Tests;

/// <summary>Listening and reading out loud, with the microphone, the speech model and the voice swapped for fakes. Nothing is heard or played.</summary>
public class VoiceTests
{
    private sealed class FakeMicrophone(bool works) : IMicrophone
    {
        private readonly CancellationTokenSource _closed = new();
        public event Action<float[]>? Arrived;
        public bool Closed => _closed.IsCancellationRequested;
        /// <summary>Unplugged: still open as far as anybody can tell, but silent.</summary>
        public bool Unplugged { get; set; }

        public void Start()
        {
            if (!works) throw new NAudio.MmException(NAudio.MmResult.BadDeviceId, "waveInOpen");
            _ = Task.Run(async () =>
            {
                for (; !Closed; await Task.Delay(5)) if (!Unplugged) Arrived?.Invoke(new float[64]);
            });
        }

        public void Dispose() => _closed.Cancel();
    }

    /// <summary>Makes out whatever it's told to.</summary>
    private sealed class FakeRecognizer(Func<float[], string> heard) : IRecognizer
    {
        public Task<string> TranscribeAsync(float[] audio, CancellationToken ct) => Task.FromResult(heard(audio));
        public ValueTask DisposeAsync() => default;
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(5);
        Assert.True(done(), what);
    }

    private static float[] Sound(double seconds, float level) => Enumerable.Repeat(level, (int)(seconds * SpeechSegmenter.SampleRate)).ToArray();

    /// <summary>Everything that comes out of a listener, in order.</summary>
    private static (VoiceListener Voice, ConcurrentQueue<string> Log) Listener(Func<float[], string> heard, Func<IMicrophone>? microphone = null)
    {
        var voice = new VoiceListener
        {
            NewMicrophone = microphone, IsSpeech = frame => frame.Max() > 0.05, Installed = _ => true, Patience = TimeSpan.FromMilliseconds(60),
            Load = (_, _) => Task.FromResult<IRecognizer>(new FakeRecognizer(heard)),
        };
        var log = new ConcurrentQueue<string>();
        voice.Heard += text => log.Enqueue("heard " + text);
        voice.StopHeard += () => log.Enqueue("stop");
        voice.Interrupted += () => log.Enqueue("interrupted");
        voice.SpeakingChanged += on => log.Enqueue(on ? "speaking" : "quiet");
        voice.Failed += log.Enqueue;
        return (voice, log);
    }

    private const string Answer = "The weather in Paris is sunny today, with a high of twenty degrees.";

    [Theory]
    // Its own voice is nobody talking.
    [InlineData("The weather in Paris is sunny today.", "")]
    [InlineData("the whether in Paris is sunny today with", "")]
    [InlineData("Stop.", "stop")]
    [InlineData("The weather in Paris is sunny stop", "stop")]
    // They get to say it again once it's quiet, because misheard bits of its own voice could be mixed in.
    [InlineData("What about tomorrow then?", "interrupted")]
    public async Task Does_not_take_its_own_voice_for_the_persons(string heard, string expected)
    {
        var (voice, log) = Listener(audio => audio.Max() > 0.3 ? "Open the calendar." : heard);
        using var _ = voice;
        await voice.StartAsync(SpeechQuality.Standard);
        voice.Saying = Answer;
        voice.Add(Sound(1, 0.2f));
        // The last of it is still on its way when it finishes.
        voice.Saying = null;
        voice.Add(Sound(0.3, 0.2f));
        voice.Add(Sound(3, 0));
        // Afterwards, everything counts again. This also shows that what came before has been dealt with.
        voice.Add(Sound(1, 0.4f));
        voice.Add(Sound(1.5, 0));
        await Until(() => log.Any(entry => entry.StartsWith("heard")), "Nothing was heard.");
        Assert.Equal([.. expected.Split(' ', StringSplitOptions.RemoveEmptyEntries), "heard Open the calendar."], log.Where(entry => entry is not ("speaking" or "quiet")));
        Assert.Single(log, "speaking");
    }

    [Fact]
    public async Task Goes_on_with_another_microphone_when_one_is_unplugged()
    {
        var opened = new List<FakeMicrophone>();
        var working = true;
        var (voice, log) = Listener(_ => "", () =>
        {
            opened.Add(new FakeMicrophone(working));
            return opened[^1];
        });
        using var _ = voice;
        await voice.StartAsync(SpeechQuality.Standard);
        await Task.Delay(300);
        Assert.Single(opened);
        opened[0].Unplugged = true;
        await Until(() => opened.Count == 2, "It didn't notice.");
        Assert.True(opened[0].Closed);
        await Task.Delay(300);
        Assert.True(voice.Active && opened.Count == 2 && log.IsEmpty);

        // There's no other one this time.
        working = false;
        opened[1].Unplugged = true;
        await Until(() => !voice.Active, "It still looks as if it was listening.");
        Assert.Contains(log, entry => entry.StartsWith("The microphone stopped working."));
        Assert.All(opened, microphone => Assert.True(microphone.Closed));
    }

    [Fact]
    public async Task Says_so_when_there_is_no_microphone()
    {
        var (voice, log) = Listener(_ => "", () => new FakeMicrophone(works: false));
        using var _ = voice;
        await voice.StartAsync(SpeechQuality.Standard);
        Assert.False(voice.Active);
        Assert.StartsWith("Couldn't use the microphone.", log.Last());
    }

    [Fact]
    public async Task Switching_models_stops_the_other_download()
    {
        var downloads = new List<(SpeechQuality Quality, Action<int> Progress, CancellationToken Cancelled, TaskCompletionSource Done)>();
        var said = new List<string>();
        using var voice = new VoiceListener
        {
            NewMicrophone = null, IsSpeech = _ => false, Installed = _ => false,
            Load = (_, _) => Task.FromResult<IRecognizer>(new FakeRecognizer(_ => "")),
            Download = (quality, progress, ct) =>
            {
                var done = new TaskCompletionSource();
                downloads.Add((quality, progress, ct, done));
                return done.Task.WaitAsync(ct);
            },
        };
        voice.Preparing += said.Add;

        // Turning voice off and on again goes on with the same one.
        _ = voice.StartAsync(SpeechQuality.Best);
        voice.Stop();
        _ = voice.StartAsync(SpeechQuality.Best);
        Assert.Single(downloads);
        downloads[0].Progress(40);
        Assert.EndsWith("40%", said[^1]);

        voice.Stop();
        var starting = voice.StartAsync(SpeechQuality.Standard);
        await Until(() => downloads.Count == 2, "The other model isn't being downloaded.");
        Assert.True(downloads[0].Cancelled.IsCancellationRequested);
        Assert.Equal(SpeechQuality.Standard, downloads[1].Quality);
        var before = said.Count;
        downloads[0].Progress(41);
        Assert.Equal(before, said.Count);
        downloads[1].Done.SetResult();
        await starting;
        Assert.True(voice.Active);
    }

    [Fact]
    public async Task Failed_downloads_say_why()
    {
        foreach (var (problem, expected) in new (Exception, string)[]
        {
            (new HttpRequestException("x"), "Couldn't download the speech model. Check your internet connection."),
            (new IOException("x", SpeechModel.DiskFull), "There isn't enough room on this PC for speech recognition. It needs 190 MB."),
        })
        {
            var failure = "";
            using var voice = new VoiceListener { NewMicrophone = null, IsSpeech = _ => false, Installed = _ => false, Download = (_, _, _) => Task.FromException(problem) };
            voice.Failed += message => failure = message;
            await voice.StartAsync(SpeechQuality.Standard);
            Assert.Equal(expected, failure);
            Assert.False(voice.Active);
        }
    }

    /// <summary>Breaks off partway, as a download does when the connection is lost.</summary>
    private sealed class Interrupted(byte[] start) : MemoryStream(start)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            await base.ReadAsync(buffer, ct) is > 0 and var read ? read : throw new IOException("Unable to read data from the transport connection.");
    }

    [Fact]
    public async Task Keeps_only_whole_speech_models()
    {
        var folder = Directory.CreateTempSubdirectory("cloudive-model");
        try
        {
            var path = Path.Combine(folder.FullName, "model.bin");
            byte[] whole = [.. "lmgg"u8, .. new byte[1_000_000]];
            foreach (var bad in new Stream[] { new MemoryStream(whole[..500_000]), new Interrupted(whole[..500_000]), new Interrupted(whole), new MemoryStream(new byte[1_000_004]), new MemoryStream("<html>Sign in</html>"u8.ToArray()) })
            {
                await Assert.ThrowsAsync<HttpRequestException>(() => SpeechModel.SaveAsync(bad, path, 1, _ => { }, default));
                Assert.Empty(folder.GetFiles());
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SpeechModel.SaveAsync(new MemoryStream(whole), path, 1, _ => { }, new CancellationToken(true)));
            Assert.Empty(folder.GetFiles());

            // One an earlier version left behind in pieces is downloaded again.
            File.WriteAllBytes(path, whole[..500_000]);
            Assert.False(SpeechModel.IsWhole(path, 1));
            await SpeechModel.SaveAsync(new MemoryStream(whole), path, 1, _ => { }, default);
            Assert.True(SpeechModel.IsWhole(path, 1));
            Assert.Equal(whole.Length, Assert.Single(folder.GetFiles()).Length);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task Reads_one_answer_at_a_time()
    {
        var voice = new FakeVoice();
        var reader = new Reader(voice);
        var changes = new List<string?>();
        reader.Changed += () => changes.Add(reader.Saying);
        reader.Failed += message => changes.Add("failed: " + message);

        var first = reader.ReadAsync("**One.**");
        var second = reader.ReadAsync("# Two");
        await first;
        // The first one ending mustn't look like the second one did.
        Assert.Equal("Two.", reader.Saying);
        voice.Finish.SetResult();
        await second;
        Assert.Null(reader.Saying);
        Assert.Equal(["One.", null, "Two.", null], changes);

        changes.Clear();
        var third = reader.ReadAsync("Three.");
        reader.Stop();
        reader.Stop();
        await third;
        await reader.ReadAsync("---");
        Assert.Equal(["Three.", null], changes);

        changes.Clear();
        var fourth = reader.ReadAsync("Four.");
        voice.Finish.SetException(new VoiceException("No voice."));
        await fourth;
        Assert.Equal(["Four.", null, "failed: No voice."], changes);
        Assert.Equal(["One.", "Two.", "Three.", "Four."], voice.Said);
    }

    /// <summary>Only as far as the sound itself, which isn't played.</summary>
    [Fact]
    public async Task Windows_voice_makes_sound_that_can_be_played()
    {
        // Some editions of Windows come without any.
        if (SpeechSynthesizer.AllVoices.Count == 0) return;
        using var voice = WindowsVoice.Open();
        using var sound = await WindowsVoice.SpeakAsync(voice, "Your alarm is set.");
        using var wave = new WaveFileReader(sound);
        Assert.Equal(WaveFormatEncoding.Pcm, wave.WaveFormat.Encoding);
        Assert.InRange(wave.TotalTime.TotalSeconds, 0.5, 6);
    }

    [Fact]
    public async Task Changes_microphone_while_it_listens()
    {
        var opened = new ConcurrentQueue<FakeMicrophone>();
        var (voice, log) = Listener(_ => "", () =>
        {
            var microphone = new FakeMicrophone(works: true);
            opened.Enqueue(microphone);
            return microphone;
        });
        using (voice)
        {
            // Nothing to change yet, and it shouldn't turn it on.
            voice.SwitchMicrophone();
            Assert.Empty(opened);
            await voice.StartAsync(SpeechQuality.Standard);
            voice.SwitchMicrophone();
            Assert.Equal(2, opened.Count);
            Assert.True(opened.First().Closed);
            Assert.False(opened.Last().Closed);
            Assert.True(voice.Active);
        }
        Assert.True(opened.Last().Closed);
        Assert.DoesNotContain(log, said => said.StartsWith("Couldn't") || said.StartsWith("The microphone"));
    }
}
