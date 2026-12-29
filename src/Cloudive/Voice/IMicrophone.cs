namespace Cloudive.Voice;

/// <summary>Where the sound comes from. Tests swap in a fake, which hears nothing.</summary>
internal interface IMicrophone : IDisposable
{
    /// <summary>A piece of 16 kHz sound. Can come from any thread.</summary>
    event Action<float[]>? Arrived;
    /// <exception cref="MicrophoneException">There isn't one, or the PC doesn't allow it.</exception>
    void Start();
}

internal sealed class MicrophoneException(Exception? inner = null) : Exception("The microphone can't be used.", inner);
