namespace Cloudive.Phone;

/// <summary>
/// How loud somebody was over the last moment, as waves that travel along the edge of the ball of light in Live. The phone's
/// speech recognition only tells how loud it is, a few times a second, so there are no separate tones to show.
/// </summary>
internal sealed class Ripples
{
    /// <summary>How long a wave takes from one end to the other, in milliseconds.</summary>
    public const int Span = 750;
    private const int Step = 15, Kept = Span / Step + 2;
    /// <summary>Without news for this long, it's quiet: the phone says nothing between two phrases.</summary>
    private const int Stale = 400;

    // The latest one is at _newest, and the one before that is before it.
    private readonly float[] _past = new float[Kept];
    private int _newest;
    private long _at, _heardAt = long.MinValue / 2;
    private float _heard, _low, _high, _between;

    /// <summary>How loud it is now, from 0 to 1, compared with how loud and how quiet it has been lately.</summary>
    public float Now => _past[_newest];

    /// <param name="level">From 0 to 1.</param>
    /// <param name="now">In milliseconds.</param>
    public void Hear(double level, long now) => (_heard, _heardAt) = ((float)Math.Clamp(level, 0, 1), now);

    /// <summary>Lets time pass, however long it has been since the last time.</summary>
    public void Pass(long now)
    {
        // Whatever was heard before that is long gone.
        if (now - _at > 2 * Span) _at = now - 2 * Span;
        for (; _at + Step <= now; _at += Step)
        {
            var level = _at + Step - _heardAt > Stale ? 0 : _heard;
            // Not every phone counts the same, and not everybody is as loud, or anywhere as quiet. So it goes by the difference.
            _low = level < _low ? level : _low + (level - _low) * 0.004f;
            _high = level > _high ? level : _high + (level - _high) * 0.004f;
            var wanted = Math.Clamp((level - _low) / Math.Max(_high - _low, 0.3f), 0, 1);
            // Up quickly, but not so much so that it would be a spike, and down a little slower.
            var next = Now + (wanted - Now) * (wanted > Now ? 0.24f : 0.15f);
            _newest = (_newest + 1) % Kept;
            _past[_newest] = next;
        }
        _between = (now - _at) / (float)Step;
    }

    /// <summary>How loud it was a while ago.</summary>
    /// <param name="share">From 0 for now to 1 for <see cref="Span"/> ago.</param>
    public float Ago(float share)
    {
        // The latest one stays where it is until there's a next one, and the others move on in between.
        var back = Math.Max(0, Math.Clamp(share, 0, 1) * Span / Step - _between);
        var whole = (int)back;
        float Back(int steps) => _past[(_newest - Math.Min(steps, Kept - 1) + Kept) % Kept];
        return Back(whole) + (Back(whole + 1) - Back(whole)) * (back - whole);
    }
}
