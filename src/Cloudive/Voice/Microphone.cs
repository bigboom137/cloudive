using NAudio;
using NAudio.Wave;

namespace Cloudive.Voice;

/// <summary>Where the sound comes from. Tests swap in a fake, which hears nothing.</summary>
internal interface IMicrophone : IDisposable
{
    /// <summary>A piece of 16 kHz sound. Can come from any thread.</summary>
    event Action<float[]>? Arrived;
    /// <exception cref="MmException">There isn't one, or Windows doesn't allow it.</exception>
    void Start();
}

/// <summary>The microphone the person chose, or whichever Windows is set to use at the moment this is made if that one isn't there.</summary>
internal sealed class Microphone : IMicrophone
{
    /// <summary>Windows only gives this much of a name here.</summary>
    private const int LongestName = 31;

    private readonly WaveInEvent _device;

    /// <summary>What the ones that are connected are called.</summary>
    public static string[] Names()
    {
        try { return [.. Enumerable.Range(0, WaveInEvent.DeviceCount).Select(i => WaveInEvent.GetCapabilities(i).ProductName)]; }
        // One was unplugged in the middle of this.
        catch (MmException) { return []; }
    }

    /// <summary>The place of one among those. -1 stands for the one Windows uses.</summary>
    internal static int Find(string[] names, string name) => name.Length == 0 ? -1 : Array.IndexOf(names, name);

    /// <summary>What there is to choose from: a name to keep, and what to show for it. One that isn't connected now stays if it's the one that's chosen.</summary>
    internal static List<(string Name, string Shown)> Choices(string[] names, string chosen)
    {
        static string Whole(string name) => name.Length < LongestName ? name : name + "\u2026";
        List<(string, string)> choices = [("", "The one Windows uses"), .. names.Where(n => n.Length > 0).Distinct().Select(n => (n, Whole(n)))];
        if (chosen.Length > 0 && !names.Contains(chosen)) choices.Add((chosen, $"{Whole(chosen)} (not connected)"));
        return choices;
    }

    private static WaveInEvent Open(string name) => new() { DeviceNumber = name.Length == 0 ? -1 : Find(Names(), name), WaveFormat = new WaveFormat(SpeechSegmenter.SampleRate, 16, 1), BufferMilliseconds = 40 };

    public event Action<float[]>? Arrived;

    /// <param name="name">One of <see cref="Names"/>, or empty for the one Windows uses.</param>
    public Microphone(string name = "")
    {
        _device = Open(name);
        _device.DataAvailable += (_, e) =>
        {
            var samples = new float[e.BytesRecorded / 2];
            for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            Arrived?.Invoke(samples);
        };
    }

    public void Start() => _device.StartRecording();

    public void Dispose()
    {
        // One that has been unplugged can refuse to be stopped or closed. There's nothing left of it to stop.
        try { _device.StopRecording(); }
        catch (MmException) { }
        try { _device.Dispose(); }
        catch (MmException) { }
    }
}
