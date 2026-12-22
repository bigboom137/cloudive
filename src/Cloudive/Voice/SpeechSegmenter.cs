namespace Cloudive.Voice;

/// <summary>Cuts a continuous 16 kHz microphone signal into separate things somebody said.</summary>
/// <param name="isSpeech">Whether one frame has speech in it. It gets every frame, in order.</param>
internal sealed class SpeechSegmenter(Func<float[], bool> isSpeech)
{
    public const int SampleRate = 16000;
    /// <summary>32 ms, the length the speech detector works in.</summary>
    public const int Frame = 512;
    private const int StartFrames = 2, PreRollFrames = 16, PauseFrames = 11, EndFrames = 32, MinVoicedFrames = 5, MaxFrames = 28 * SampleRate / Frame;

    private readonly List<float> _pending = [];
    private readonly Queue<float[]> _preRoll = new();
    private readonly List<float> _speech = [];
    private int _voicedRun, _quietRun, _voiced, _length;

    public bool Speaking { get; private set; }

    /// <summary>Raised with the audio so far at a short pause, when the phrase is probably over but may carry on.</summary>
    public event Action<float[]>? Paused;

    /// <summary>
    /// Raised with the audio of each finished phrase, and whether nothing was said after the last pause. If so,
    /// the audio that came with the pause already had all of it.
    /// </summary>
    public event Action<float[], bool>? Phrase;

    public void Add(ReadOnlySpan<float> samples)
    {
        foreach (var s in samples) _pending.Add(s);
        var used = 0;
        for (; _pending.Count - used >= Frame; used += Frame) AddFrame(_pending.GetRange(used, Frame).ToArray());
        _pending.RemoveRange(0, used);
    }

    private void AddFrame(float[] frame)
    {
        var voiced = isSpeech(frame);

        if (!Speaking)
        {
            _preRoll.Enqueue(frame);
            if (_preRoll.Count > PreRollFrames) _preRoll.Dequeue();
            _voicedRun = voiced ? _voicedRun + 1 : 0;
            if (_voicedRun < StartFrames) return;

            Speaking = true;
            foreach (var earlier in _preRoll) _speech.AddRange(earlier);
            _preRoll.Clear();
            (_voiced, _quietRun, _length) = (_voicedRun, 0, 0);
            return;
        }

        _speech.AddRange(frame);
        _length++;
        if (voiced) (_voiced, _quietRun) = (_voiced + 1, 0);
        else _quietRun++;

        var enough = _voiced >= MinVoicedFrames;
        if (_quietRun < EndFrames && _length < MaxFrames)
        {
            if (_quietRun == PauseFrames && enough) Paused?.Invoke(_speech.ToArray());
            return;
        }

        var phrase = _speech.ToArray();
        var paused = _quietRun >= PauseFrames;
        Reset();
        if (enough) Phrase?.Invoke(phrase, paused);
    }

    public void Reset()
    {
        _speech.Clear();
        _preRoll.Clear();
        (Speaking, _voicedRun, _quietRun, _voiced, _length) = (false, 0, 0, 0, 0);
    }
}
