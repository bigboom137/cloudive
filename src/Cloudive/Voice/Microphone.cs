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

/// <summary>Whichever microphone Windows is set to use at the moment this is made.</summary>
internal sealed class Microphone : IMicrophone
{
    private readonly WaveInEvent _device = new() { DeviceNumber = -1, WaveFormat = new WaveFormat(SpeechSegmenter.SampleRate, 16, 1), BufferMilliseconds = 40 };

    public event Action<float[]>? Arrived;

    public Microphone() => _device.DataAvailable += (_, e) =>
    {
        var samples = new float[e.BytesRecorded / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
        Arrived?.Invoke(samples);
    };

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
