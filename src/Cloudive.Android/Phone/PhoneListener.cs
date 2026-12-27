using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using Android.Speech;
using Cloudive.Voice;

namespace Cloudive.Phone;

/// <summary>
/// Turns speech into text with the phone's own speech recognition, on the phone itself where it can. It listens to one
/// phrase at a time, so this starts it again after each. Everything here has to happen on the main thread.
/// </summary>
internal sealed class PhoneListener(Context context) : Java.Lang.Object, IRecognitionListener
{
    private readonly Handler _main = new(Looper.MainLooper!);
    private SpeechRecognizer? _recognizer;
    private bool _onPhone, _stopped, _inCall;
    private int _failures;
    /// <summary>The microphone the person chose. With none, speech recognition opens one itself.</summary>
    private ChosenMicrophone? _own;
    private bool _waits;
    /// <summary>Whether this phone's speech recognition takes sound from somebody else, as far as is known. Nothing says so, other than trying.</summary>
    private static bool _takesSound = true;

    public bool Active { get; private set; }

    public event Action<string>? Heard;
    /// <summary>What it has made out so far of what's still being said.</summary>
    public event Action<string>? Hearing;
    public event Action? StopHeard, Ready;
    public event Action<bool>? SpeakingChanged;
    /// <summary>How loud it is, from 0 to 1.</summary>
    public event Action<double>? Level;
    public event Action<string>? Failed;
    /// <summary>Something worth telling the person that doesn't hold anything up.</summary>
    public event Action<string>? Noted;

    /// <summary>Whether what it heard was only Cloudive itself, talking. That's left out, as if it had been quiet.</summary>
    public Func<string, bool> IsOwnVoice { get; set; } = _ => false;

    public static bool Allowed(Context context) => context.CheckSelfPermission(Android.Manifest.Permission.RecordAudio) == Permission.Granted;

    private bool InCall => context.GetSystemService(Context.AudioService) is AudioManager { Mode: Mode.InCall or Mode.InCommunication };

    /// <summary>What's said to somebody on the phone isn't meant for Cloudive. During the call, the microphone can still be turned on again.</summary>
    private bool EndsForCall()
    {
        if (_inCall || !InCall) return false;
        Fail("The microphone is off, because you're in a call.");
        return true;
    }

    private static bool WorksOnPhone(Context context) => OperatingSystem.IsAndroidVersionAtLeast(31) && SpeechRecognizer.IsOnDeviceRecognitionAvailable(context);

    public void Start()
    {
        if (Active) return;
        _onPhone = WorksOnPhone(context);
        if (!_onPhone && !SpeechRecognizer.IsRecognitionAvailable(context))
        {
            Failed?.Invoke("This phone has no speech recognition. Installing or turning on the Google app usually adds it.");
            return;
        }
        (Active, _failures, _inCall) = (true, 0, InCall);
        OpenOwn();
        // It can take a second before anything comes from a wireless one, and what's said until then would be lost.
        _waits = _own is { Wireless: true };
        if (_waits) _main.PostDelayed(StopWaiting, 2500);
        else Listen();
    }

    private void StopWaiting()
    {
        if (!_waits || !Active) return;
        _waits = false;
        Listen();
    }

    private void OpenOwn()
    {
        if (!_takesSound || !OperatingSystem.IsAndroidVersionAtLeast(33) || ChosenMicrophone.Open(context, PhoneSettings.Current.Microphone) is not { } own) return;
        _own = own;
        void Here(Action what) => _main.Post(() => { if (Active && _own == own) what(); });
        own.Level += level => Here(() => Level?.Invoke(level));
        own.Sounds += () => Here(StopWaiting);
        own.Ignored += () => Here(GiveUpOwn);
        own.Lost += () => Here(ListenWithoutOwn);
        own.Start();
    }

    private void ListenWithoutOwn()
    {
        _waits = false;
        CloseOwn();
        Release();
        ListenAgain(100);
    }

    private void GiveUpOwn()
    {
        _takesSound = false;
        ListenWithoutOwn();
        Noted?.Invoke("This phone's speech recognition doesn't work with the microphone you chose, so it's using the one the phone chooses.");
    }

    private void CloseOwn()
    {
        _own?.Dispose();
        _own = null;
    }

    public void Stop()
    {
        if (!Active) return;
        Active = false;
        _main.RemoveCallbacksAndMessages(null);
        Release();
        CloseOwn();
    }

    private void Release()
    {
        _recognizer?.Cancel();
        _recognizer?.Destroy();
        _recognizer = null;
    }

    private void Listen()
    {
        if (!Active || EndsForCall()) return;
        _stopped = false;
        if (_recognizer is null)
        {
            _recognizer = _onPhone && OperatingSystem.IsAndroidVersionAtLeast(31) ? SpeechRecognizer.CreateOnDeviceSpeechRecognizer(context) : SpeechRecognizer.CreateSpeechRecognizer(context);
            _recognizer!.SetRecognitionListener(this);
        }
        var listen = new Intent(RecognizerIntent.ActionRecognizeSpeech)
            .PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm)
            .PutExtra(RecognizerIntent.ExtraPartialResults, true);
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) _own?.HandOver(listen);
        _recognizer.StartListening(listen);
    }

    private void ListenAgain(int wait) => _main.PostDelayed(Listen, wait);

    private void Fail(string message)
    {
        Stop();
        Failed?.Invoke(message);
    }

    private static string Best(Bundle? results) => results?.GetStringArrayList(SpeechRecognizer.ResultsRecognition)?.FirstOrDefault()?.Trim() ?? "";

    public void OnReadyForSpeech(Bundle? @params)
    {
        _own?.Taken();
        // It can still be on its way when this has just been told to stop.
        if (Active) Ready?.Invoke();
    }

    public void OnBeginningOfSpeech()
    {
        _failures = 0;
        if (Active) SpeakingChanged?.Invoke(true);
    }

    // About -2 for a quiet room to 10 for speaking up.
    public void OnRmsChanged(float rmsdB)
    {
        if (Active && _own is null) Level?.Invoke(Math.Clamp((rmsdB + 2) / 12, 0, 1));
    }

    public void OnEndOfSpeech()
    {
        _own?.EndPhrase();
        SpeakingChanged?.Invoke(false);
    }

    public void OnPartialResults(Bundle? partialResults)
    {
        var text = Best(partialResults);
        if (text.Length == 0 || !Active || _stopped || IsOwnVoice(text)) return;
        // Stopping shouldn't wait for the pause after the word.
        if (Spoken.IsStop(text))
        {
            _stopped = true;
            StopHeard?.Invoke();
        }
        else Hearing?.Invoke(text);
    }

    public void OnResults(Bundle? results)
    {
        if (!Active || EndsForCall()) return;
        _failures = 0;
        var text = Best(results);
        if (IsOwnVoice(text)) { }
        else if (Spoken.IsStop(text))
        {
            if (!_stopped) StopHeard?.Invoke();
        }
        else if (text.Length > 0) Heard?.Invoke(text);
        ListenAgain(120);
    }

    public void OnError(SpeechRecognizerError error)
    {
        if (!Active) return;
        _own?.EndPhrase();
        SpeakingChanged?.Invoke(false);
        // Nothing was said, which is no reason to stop.
        if (error is SpeechRecognizerError.NoMatch or SpeechRecognizerError.SpeechTimeout)
        {
            // It works, so whatever went wrong before this is over.
            _failures = 0;
            ListenAgain(120);
            return;
        }
        if (error == SpeechRecognizerError.InsufficientPermissions)
        {
            Fail("Cloudive isn't allowed to use the microphone. Turn it on in Settings.");
            return;
        }
        if (_own is not null && error == SpeechRecognizerError.Audio)
        {
            GiveUpOwn();
            return;
        }
        // Such as a language that hasn't been downloaded, which the phone's usual recognition may still know.
        if (_onPhone && error is not (SpeechRecognizerError.RecognizerBusy or SpeechRecognizerError.Client) && SpeechRecognizer.IsRecognitionAvailable(context)) _onPhone = false;
        else if (++_failures > 4)
        {
            Fail(error is SpeechRecognizerError.Network or SpeechRecognizerError.NetworkTimeout
                ? "Speech recognition couldn't reach the internet."
                : "Speech recognition stopped working. Try turning the microphone on again.");
            return;
        }
        Release();
        ListenAgain(400);
    }

    public void OnBufferReceived(byte[]? buffer) { }
    public void OnEvent(int eventType, Bundle? @params) { }
}
