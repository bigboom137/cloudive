using Android.Content;
using Android.Media;
using Android.OS;
using Android.Speech.Tts;

namespace Cloudive.Phone;

/// <summary>Reads out loud with the phone's own voice. Everything here has to be called on the main thread, and calls back on it.</summary>
internal sealed class Speaker(Context context) : IDisposable
{
    private readonly Handler _main = new(Looper.MainLooper!);
    private readonly AudioManager _audio = (AudioManager)context.GetSystemService(Context.AudioService)!;
    private TextToSpeech? _voice;
    private AudioFocusRequestClass? _focus;
    private bool _ready;
    private string _waiting = "";
    private int _turn;
    private Action? _done;

    public bool Talking { get; private set; }
    /// <summary>1 is the voice's usual speed.</summary>
    public float Speed { get; set; } = 1;
    /// <summary>Raised with each word, for something on the screen to move along with.</summary>
    public event Action? Word;
    public event Action? Changed;
    public event Action<string>? Failed;

    /// <param name="done">Called when it has said all of it, but not if it's stopped first.</param>
    public void Say(string text, Action? done = null)
    {
        Hush();
        if (string.IsNullOrWhiteSpace(text))
        {
            done?.Invoke();
            return;
        }
        (_done, _waiting, Talking) = (done, text, true);
        Changed?.Invoke();
        if (_voice is null) _voice = new TextToSpeech(context, new Starting(this));
        else if (_ready) Begin();
    }

    public void Hush()
    {
        _turn++;
        (_done, _waiting) = (null, "");
        if (_ready) _voice?.Stop();
        Release();
        if (!Talking) return;
        Talking = false;
        Changed?.Invoke();
    }

    private void Begin()
    {
        if (_waiting.Length == 0) return;
        var use = new AudioAttributes.Builder().SetUsage(AudioUsageKind.Assistant)!.SetContentType(AudioContentType.Speech)!.Build()!;
        _voice!.SetAudioAttributes(use);
        _voice.SetSpeechRate(Speed);
        // Music gets quieter in the meantime.
        _focus = new AudioFocusRequestClass.Builder(AudioFocus.GainTransientMayDuck).SetAudioAttributes(use)!.Build();
        if (_focus is not null) _audio.RequestAudioFocus(_focus);
        var parts = Parts(_waiting).ToList();
        _waiting = "";
        for (var i = 0; i < parts.Count; i++)
            _voice.Speak(parts[i], i == 0 ? QueueMode.Flush : QueueMode.Add, null, $"{_turn}{(i == parts.Count - 1 ? "!" : "")}");
    }

    /// <summary>It only takes so much at once.</summary>
    private static IEnumerable<string> Parts(string text)
    {
        const int Most = 3000;
        while (text.Length > Most)
        {
            var end = text.LastIndexOfAny(['.', '\n', '!', '?'], Most - 1);
            if (end < Most / 2) end = Most - 1;
            yield return text[..(end + 1)];
            text = text[(end + 1)..];
        }
        yield return text;
    }

    private AudioFocusRequestClass? _quiet;

    /// <summary>Has whatever else is playing wait, for as long as this is on.</summary>
    public void PauseOthers(bool on)
    {
        if (on == _quiet is not null) return;
        if (!on)
        {
            _audio.AbandonAudioFocusRequest(_quiet!);
            _quiet = null;
            return;
        }
        var use = new AudioAttributes.Builder().SetUsage(AudioUsageKind.Assistant)!.SetContentType(AudioContentType.Speech)!.Build()!;
        _quiet = new AudioFocusRequestClass.Builder(AudioFocus.GainTransient).SetAudioAttributes(use)!.Build();
        if (_quiet is not null) _audio.RequestAudioFocus(_quiet);
    }

    private void Release()
    {
        if (_focus is not null) _audio.AbandonAudioFocusRequest(_focus);
        _focus = null;
    }

    private void Finish(string? id, bool failed)
    {
        if (id is null || !id.StartsWith(_turn.ToString()) || id.TrimEnd('!') != _turn.ToString() || !failed && !id.EndsWith('!')) return;
        var done = _done;
        Hush();
        if (failed) Failed?.Invoke("Your phone's voice couldn't read that out loud.");
        done?.Invoke();
    }

    private void Started(bool worked)
    {
        if (_voice is null) return;
        if (!worked)
        {
            _voice.Shutdown();
            _voice = null;
            var done = _done;
            Hush();
            Failed?.Invoke("This phone has no voice to read out loud with. Look for Text-to-speech in its settings.");
            done?.Invoke();
            return;
        }
        _ready = true;
        _voice.SetOnUtteranceProgressListener(new Progress(this));
        Begin();
    }

    public void Dispose()
    {
        Hush();
        PauseOthers(false);
        _voice?.Shutdown();
        (_voice, _ready) = (null, false);
    }

    private sealed class Starting(Speaker speaker) : Java.Lang.Object, TextToSpeech.IOnInitListener
    {
        public void OnInit(OperationResult status) => speaker._main.Post(() => speaker.Started(status == OperationResult.Success));
    }

    private sealed class Progress(Speaker speaker) : UtteranceProgressListener
    {
        public override void OnStart(string? utteranceId) { }
        public override void OnDone(string? utteranceId) => speaker._main.Post(() => speaker.Finish(utteranceId, failed: false));
        [Obsolete("Android still asks for it.")]
        public override void OnError(string? utteranceId) => speaker._main.Post(() => speaker.Finish(utteranceId, failed: true));
        public override void OnRangeStart(string? utteranceId, int start, int end, int frame) => speaker._main.Post(() => { if (speaker.Talking) speaker.Word?.Invoke(); });
    }
}
