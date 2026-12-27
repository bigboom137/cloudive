using System.Runtime.Versioning;
using Android.Content;
using Android.Media;
using Android.OS;
using Android.Speech;
using Android.Systems;

namespace Cloudive.Phone;

/// <summary>
/// Records from the microphone the person chose and hands the sound to the phone's speech recognition, which otherwise
/// opens one by itself and can't be told which. The events can come from any thread, everything else is for the main one.
/// </summary>
internal sealed class ChosenMicrophone : IDisposable
{
    private const int Rate = 16000, Piece = Rate * 2 / 25;
    /// <summary>How much sound may be left lying before it's clear that nobody is going to take it.</summary>
    private const int Patience = Rate * 2 * 2;

    private readonly AudioManager _sounds;
    private readonly AudioRecord _record;
    private readonly bool _routed;
    private readonly object _gate = new();
    private ParcelFileDescriptor? _in, _out;
    private bool _taken, _heard, _told;
    private int _left;
    private volatile bool _over;

    public bool Wireless { get; }

    /// <summary>How loud it is, from 0 to 1.</summary>
    public event Action<double>? Level;
    /// <summary>The first sound has come from it.</summary>
    public event Action? Sounds;
    /// <summary>Speech recognition says it's listening, but doesn't take any of this.</summary>
    public event Action? Ignored;
    /// <summary>Nothing more will come from it.</summary>
    public event Action? Lost;

    private ChosenMicrophone(AudioManager sounds, AudioRecord record, bool wireless, bool routed) => (_sounds, _record, Wireless, _routed) = (sounds, record, wireless, routed);

    private static IEnumerable<AudioDeviceInfo> Inputs(AudioManager sounds) => sounds.GetDevices(GetDevicesTargets.Inputs) ?? [];

    private static Mic? About(AudioDeviceInfo device) => Mic.From((int)device.Type, device.ProductName);

    /// <summary>The ones that are connected.</summary>
    public static IEnumerable<Mic> There(Context context) =>
        Inputs((AudioManager)context.GetSystemService(Context.AudioService)!).Select(About).OfType<Mic>();

    /// <returns>Null if none is chosen, or it isn't connected or can't be used, which leaves it to the phone.</returns>
    [SupportedOSPlatform("android33.0")]
    public static ChosenMicrophone? Open(Context context, string key)
    {
        if (Mic.Read(key) is not { } mic) return null;
        var sounds = (AudioManager)context.GetSystemService(Context.AudioService)!;
        // A phone has several of its own. The one at the bottom is the one to talk into.
        if (Inputs(sounds).Where(d => About(d) == mic).OrderBy(d => d.Address == "bottom" ? 0 : 1).FirstOrDefault() is not { } device) return null;
        AudioRecord? record = null;
        var routed = false;
        try
        {
            record = new AudioRecord.Builder().SetAudioSource(AudioSource.VoiceRecognition)!
                .SetAudioFormat(new AudioFormat.Builder().SetEncoding(Encoding.Pcm16bit)!.SetSampleRate(Rate)!.SetChannelMask((ChannelOut)(int)ChannelIn.Mono)!.Build()!)!
                .SetBufferSizeInBytes(Rate)!.Build()!;
            record.SetPreferredDevice(device);
            // Bluetooth headsets only turn their microphone on for this, as they would for a call.
            if (mic.Wireless && sounds.AvailableCommunicationDevices.FirstOrDefault(d => About(d) == mic) is { } headset) routed = sounds.SetCommunicationDevice(headset);
            return new ChosenMicrophone(sounds, record, mic.Wireless, routed);
        }
        catch (Exception e) when (e is Java.Lang.UnsupportedOperationException or Java.Lang.IllegalArgumentException or Java.Lang.IllegalStateException or Java.Lang.SecurityException)
        {
            Android.Util.Log.Warn("Cloudive", $"Couldn't use the chosen microphone: {e.Message}");
            record?.Release();
            if (routed) sounds.ClearCommunicationDevice();
            return null;
        }
    }

    public void Start() => new Thread(Record) { IsBackground = true, Name = "microphone" }.Start();

    private void Record()
    {
        var sound = new byte[Piece];
        try
        {
            _record.StartRecording();
            while (!_over)
            {
                var length = _record.Read(sound, 0, sound.Length);
                if (_over) break;
                if (length <= 0)
                {
                    Tell(ref _told, Lost);
                    break;
                }
                if (!_heard && sound.AsSpan(0, length).IndexOfAnyExcept((byte)0) >= 0) Tell(ref _heard, Sounds);
                Level?.Invoke(Mic.Loudness(sound.AsSpan(0, length)));
                Give(sound, length);
            }
            _record.Stop();
        }
        catch (Java.Lang.IllegalStateException) { if (!_over) Tell(ref _told, Lost); }
        finally { _record.Release(); }
    }

    private static void Tell(ref bool told, Action? what)
    {
        if (told) return;
        told = true;
        what?.Invoke();
    }

    private void Give(byte[] sound, int length)
    {
        lock (_gate)
        {
            if (_out is null) return;
            try
            {
                Os.Write(_out.FileDescriptor, sound, 0, length);
                _left = 0;
            }
            catch (ErrnoException e) when (e.Errno == OsConstants.Eagain)
            {
                // Full. Until it says that it's ready, it may only be slow to start.
                if (_taken && (_left += length) > Patience) Tell(ref _told, Ignored);
            }
            // It has heard enough, or it's gone.
            catch (Exception e) when (e is ErrnoException or Java.IO.IOException) { CloseOut(); }
        }
    }

    /// <summary>Has speech recognition listen to this, for one phrase.</summary>
    [SupportedOSPlatform("android33.0")]
    public void HandOver(Intent listen)
    {
        EndPhrase();
        try
        {
            var pipe = ParcelFileDescriptor.CreatePipe()!;
            lock (_gate)
            {
                (_in, _out, _taken, _left) = (pipe[0], pipe[1], false, 0);
                // Otherwise recording would get stuck whenever nobody takes the sound.
                Os.FcntlInt(_out.FileDescriptor!, OsConstants.FSetfl, OsConstants.ONonblock);
            }
        }
        catch (Exception e) when (e is ErrnoException or Java.IO.IOException)
        {
            EndPhrase();
            return;
        }
        listen.PutExtra(RecognizerIntent.ExtraAudioSource, _in)
            .PutExtra(RecognizerIntent.ExtraAudioSourceChannelCount, 1)
            .PutExtra(RecognizerIntent.ExtraAudioSourceEncoding, (int)Encoding.Pcm16bit)
            .PutExtra(RecognizerIntent.ExtraAudioSourceSamplingRate, Rate);
    }

    /// <summary>Speech recognition has its own hold of the sound now.</summary>
    public void Taken()
    {
        lock (_gate)
        {
            _taken = true;
            _in?.Close();
            _in = null;
        }
    }

    /// <summary>What comes after this isn't part of the phrase.</summary>
    public void EndPhrase()
    {
        lock (_gate)
        {
            CloseOut();
            _in?.Close();
            _in = null;
        }
    }

    private void CloseOut()
    {
        _out?.Close();
        _out = null;
    }

    public void Dispose()
    {
        if (_over) return;
        // The recording lets go of the microphone itself, within a piece of sound.
        _over = true;
        EndPhrase();
        if (_routed && OperatingSystem.IsAndroidVersionAtLeast(31)) _sounds.ClearCommunicationDevice();
    }
}
