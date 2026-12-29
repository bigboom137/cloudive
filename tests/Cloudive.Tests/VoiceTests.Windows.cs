using Cloudive.Voice;
using NAudio.Wave;
using Windows.Media.SpeechSynthesis;

namespace Cloudive.Tests;

// Windows' own voice.
public partial class VoiceTests
{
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
}
