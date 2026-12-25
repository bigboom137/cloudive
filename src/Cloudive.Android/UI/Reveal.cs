using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>A wave of light that goes up the screen when Cloudive is called.</summary>
internal sealed class Surge(Context context) : View(context)
{
    private const float Time = 1050;
    private readonly Aurora _light = new(context, Light.Surge);
    private long _from = -10_000;

    public void Rise()
    {
        if (!Aurora.Flows || !Motion.On) return;
        _from = SystemClock.UptimeMillis();
        Invalidate();
    }

    public void Fall()
    {
        _from = -10_000;
        Invalidate();
    }

    protected override void OnDraw(Canvas canvas)
    {
        var way = (SystemClock.UptimeMillis() - _from) / Time;
        if (way >= 1) return;
        canvas.DrawRect(0, 0, Width, Height, _light.At(Width, Height, 0.62f * MathF.Pow(1 - way, 1.4f), 0.12f + 0.8f * Motion.Settle.GetInterpolation(way)));
        PostInvalidateOnAnimation();
    }
}

internal static class Revealing
{
    /// <summary>Lets words come up one after another, in the places they'll have when all of them are there.</summary>
    public static void Reveal(this TextView view)
    {
        if (!Motion.On || view.TextFormatted is not { } words || words.Length() == 0) return;
        var text = new SpannableString(words);
        var length = text.Length();
        var veil = new Veil();
        text.SetSpan(veil, 0, length, SpanTypes.InclusiveInclusive);
        view.SetText(text, TextView.BufferType.Spannable);
        // The layout has its own idea of where each letter is, so each part of the wave is a span of its own.
        const int Steps = 6;
        var fades = Enumerable.Range(0, Steps).Select(i => new Faded((i + 0.5f) / Steps)).ToArray();
        var shown = (ISpannable)view.TextFormatted!;
        var last = -1;
        Motion.Run(Math.Clamp(length * 7, 350, 1700), Motion.Settle, share =>
        {
            // Something else may have been put in it by now.
            if (view.TextFormatted is not ISpannable now || now.GetSpanStart(veil) < 0) return;
            var wide = Math.Clamp(length / 4, 12, 90);
            var front = (int)(share * (length + wide));
            if (front == last) return;
            last = front;
            for (var i = 0; i < Steps; i++)
            {
                // The faintest is furthest ahead.
                int from = Math.Clamp(front - (i + 1) * wide / Steps, 0, length), to = Math.Clamp(front - i * wide / Steps, 0, length);
                now.RemoveSpan(fades[i]);
                if (to > from) now.SetSpan(fades[i], from, to, SpanTypes.ExclusiveExclusive);
            }
            now.RemoveSpan(veil);
            now.SetSpan(veil, Math.Min(front, length), length, SpanTypes.InclusiveInclusive);
        }, () =>
        {
            if (view.TextFormatted is not ISpannable now) return;
            now.RemoveSpan(veil);
            foreach (var fade in fades) now.RemoveSpan(fade);
        });
    }

    private sealed class Veil : CharacterStyle, IUpdateAppearance
    {
        public override void UpdateDrawState(TextPaint? paint) { if (paint is not null) (paint.Alpha, paint.BgColor) = (0, 0); }
    }

    private sealed class Faded(float share) : CharacterStyle, IUpdateAppearance
    {
        public override void UpdateDrawState(TextPaint? paint) { if (paint is not null) paint.Alpha = (int)(paint.Alpha * share); }
    }
}
