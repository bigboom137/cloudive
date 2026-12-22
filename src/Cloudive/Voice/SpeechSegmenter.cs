namespace Cloudive.Voice;

/// <summary>Cuts a continuous 16 kHz microphone signal into separate things somebody said.</summary>
internal sealed class SpeechSegmenter
{
    public const int SampleRate = 16000;
    private const int Frame = SampleRate / 50; // 20 ms
    private const int StartFrames = 4, PreRollFrames = 20, EndFrames = 45, MinVoicedFrames = 14, MaxFrames = 50 * 30;

    private readonly List<float> _pending = [];
    private readonly Queue<float[]> _preRoll = new();
    private readonly List<float> _speech = [];
    private double _floor = 0.004;
    private int _loudRun, _quietRun, _voiced, _length;

    public bool Speaking { get; private set; }

    /// <summary>Raised with the audio of each finished phrase.</summary>
    public event Action<float[]>? Phrase;

    public void Add(ReadOnlySpan<float> samples)
    {
        foreach (var s in samples) _pending.Add(s);
        var used = 0;
        for (; _pending.Count - used >= Frame; used += Frame) AddFrame(_pending.GetRange(used, Frame).ToArray());
        _pending.RemoveRange(0, used);
    }

    private void AddFrame(float[] frame)
    {
        var level = Math.Sqrt(frame.Sum(s => (double)s * s) / frame.Length);
        var loud = level > Math.Max(0.010, _floor * 3.2);

        if (!Speaking)
        {
            // Follow the room's background noise: quickly down, slowly up.
            _floor += (level - _floor) * (level < _floor ? 0.2 : 0.01);
            _preRoll.Enqueue(frame);
            if (_preRoll.Count > PreRollFrames) _preRoll.Dequeue();
            _loudRun = loud ? _loudRun + 1 : 0;
            if (_loudRun < StartFrames) return;

            Speaking = true;
            foreach (var earlier in _preRoll) _speech.AddRange(earlier);
            _preRoll.Clear();
            (_voiced, _quietRun, _length) = (_loudRun, 0, 0);
            return;
        }

        _speech.AddRange(frame);
        _length++;
        if (loud) (_voiced, _quietRun) = (_voiced + 1, 0);
        else _quietRun++;
        if (_quietRun < EndFrames && _length < MaxFrames) return;

        var phrase = _speech.ToArray();
        var enough = _voiced >= MinVoicedFrames;
        Reset();
        if (enough) Phrase?.Invoke(phrase);
    }

    public void Reset()
    {
        _speech.Clear();
        _preRoll.Clear();
        (Speaking, _loudRun, _quietRun, _voiced, _length) = (false, 0, 0, 0, 0);
    }
}
