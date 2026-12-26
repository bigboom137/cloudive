using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Cloudive.Phone;

namespace Cloudive.UI;

/// <summary>What <see cref="Aurora"/> can paint: just its colors, light from the edges, a wave going up the screen, a ball, or a veil.</summary>
internal enum Light { Field, Edge, Surge, Orb, Veil }

/// <summary>
/// The light Cloudive shows itself with: sky blue, sea green, violet and a little sunrise, always slowly flowing into one
/// another. In another color than the usual blue, all four are as far from these as that is. The phone's graphics chip works it out from Android 13 on. Before that it's a plain gradient.
/// </summary>
internal sealed class Aurora
{
    private const string Source = """
        uniform float2 size;
        uniform float time;
        uniform float energy;
        uniform float extra;
        uniform float mode;
        uniform float heard[20];
        uniform float3 sky;
        uniform float3 sea;
        uniform float3 dusk;
        uniform float3 dawn;

        float3 flow(float2 q) {
            float a = 0.5 + 0.5 * sin(q.x * 3.4 + time * 0.9 + 1.3 * sin(q.y * 2.6 - time * 0.6));
            float b = 0.5 + 0.5 * sin(q.y * 3.0 - time * 0.7 + 1.5 * sin(q.x * 2.9 + time * 0.5));
            float d = 0.5 + 0.5 * sin((q.x + q.y) * 2.2 + time * 0.45);
            float3 c = mix(mix(sky, sea, a), dusk, b * 0.75);
            return mix(c, dawn, d * d * 0.5);
        }

        float box(float2 p, float2 reach, float r) {
            float2 d = abs(p) - reach + r;
            return length(max(d, 0.0)) + min(max(d.x, d.y), 0.0) - r;
        }

        // From 0 at the bottom of the ball to 1 at its top, on both sides.
        float wave(float along) {
            float at = along * 17.0 + 1.0;
            float sum = 0.0;
            for (int i = 0; i < 20; i++) {
                float d = abs(at - float(i));
                float far = max(1.5 - d, 0.0);
                sum += heard[i] * (d < 0.5 ? 0.75 - d * d : 0.5 * far * far);
            }
            return sum;
        }

        half4 main(float2 p) {
            float2 q = p / max(size.x, 1.0);
            float3 c = flow(q);
            float a = 1.0;
            if (mode > 3.5) {
                float drift = sin(q.x * 5.0 + time * 0.8 + 2.0 * sin(q.y * 3.0 - time * 0.5));
                a = extra * (0.10 + 0.07 * drift);
            } else if (mode > 2.5) {
                float2 u = (p - size * 0.5) / (min(size.x, size.y) * 0.5);
                float r = length(u);
                float turn = atan(u.y, u.x);
                float sway = 0.018 + 0.04 * energy;
                float rim = 0.60 + 0.12 * energy + sway * sin(turn * 2.0 + time * 1.3) + sway * 0.7 * sin(turn * 3.0 - time * 1.9);
                float voice = wave(abs(atan(u.x, u.y)) / 3.14159265);
                rim += 0.20 * voice;
                float body = 1.0 - smoothstep(rim - 0.03, rim + 0.01, r);
                float halo = exp(-max(r - rim, 0.0) * 8.0) * (0.35 + 0.3 * energy) * (1.0 - smoothstep(0.8, 1.0, r));
                c = flow(u * 0.8 + float2(time * 0.13, -time * 0.1));
                c += 0.38 * (1.0 - smoothstep(0.0, 0.62, length(u - float2(-0.2, -0.26))));
                c -= 0.10 * smoothstep(rim - 0.35, rim, r);
                c *= 1.0 + 0.35 * voice * smoothstep(rim - 0.45, rim, r);
                a = max(body, halo);
            } else if (mode > 1.5) {
                float y = 1.0 - p.y / size.y;
                float x = abs(p.x / size.x - 0.5) * 2.0;
                float front = extra * 1.55 - 0.16 * x * x + 0.025 * sin(q.x * 9.0 + time * 4.0);
                a = energy * smoothstep(front - 0.6, front, y) * (1.0 - smoothstep(front, front + 0.05, y));
            } else if (mode > 0.5) {
                float d = -box(p - size * 0.5, size * 0.5, extra);
                float depth = energy * (0.74 + 0.26 * sin(q.x * 6.0 + q.y * 4.0 + time * 1.5));
                a = 0.92 * pow(clamp(1.0 - d / depth, 0.0, 1.0), 2.3);
            }
            return half4(half3(clamp(c, 0.0, 1.0) * a), a);
        }
        """;

    private static readonly (string Name, Color Usual)[] Colors = [("sky", new Color(0x21, 0x91, 0xF7)), ("sea", new Color(0x4D, 0xDB, 0xE6)), ("dusk", new Color(0x8C, 0x73, 0xFA)), ("dawn", new Color(0xFF, 0xA3, 0x8F))];

    /// <summary>Whether the phone can paint more than the plain colors.</summary>
    public static bool Flows => OperatingSystem.IsAndroidVersionAtLeast(33);

    private readonly Light _light;
    private readonly Color[] _colors;
    private readonly RuntimeShader? _shader;
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly Matrix _turn = new();
    private Shader? _plain;
    private (float, float) _size;
    /// <summary>One more at either end than there is to see, so that the two sides of the ball meet without a crease.</summary>
    private readonly float[] _heard = new float[20];

    /// <summary>Sends waves along the edge of a ball. They get lower on their way, and take their time at both ends, where the two sides meet.</summary>
    /// <param name="strength">From 0 for none to 1.</param>
    public void Ripple(Ripples ripples, float strength)
    {
        for (var i = 1; i < _heard.Length - 1; i++)
        {
            var along = (i - 1) / 17f;
            _heard[i] = ripples.Ago(along * along * (3 - 2 * along)) * (1 - 0.45f * along) * strength;
        }
        (_heard[0], _heard[^1]) = (_heard[2], _heard[^3]);
    }

    /// <summary>How high a wave is there, as the graphics chip works it out as well.</summary>
    /// <param name="along">From 0 at the bottom of the ball to 1 at its top.</param>
    public float Wave(float along)
    {
        var at = along * 17 + 1;
        var sum = 0f;
        for (var i = 0; i < _heard.Length; i++)
        {
            float d = Math.Abs(at - i), far = Math.Max(1.5f - d, 0);
            sum += _heard[i] * (d < 0.5f ? 0.75f - d * d : 0.5f * far * far);
        }
        return sum;
    }

    public Aurora(Context context, Light light)
    {
        _light = light;
        _colors = [.. Colors.Select(c => context.Dye(c.Usual))];
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        _paint.SetShader(_shader = new RuntimeShader(Source));
        for (var i = 0; i < Colors.Length; i++) _shader.SetFloatUniform(Colors[i].Name, _colors[i].R / 255f, _colors[i].G / 255f, _colors[i].B / 255f);
    }

    /// <summary>What to paint with now.</summary>
    /// <param name="energy">How lively it is, how strong a wave is, or how far in from the edges it reaches.</param>
    /// <param name="extra">How far up a wave is, how round the corners are, or how thick a veil is.</param>
    public Paint At(float width, float height, float energy = 0, float extra = 0)
    {
        var time = Motion.On ? SystemClock.UptimeMillis() % 1_000_000 / 1000f : 8;
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && _shader is { } shader)
        {
            shader.SetFloatUniform("size", width, height);
            shader.SetFloatUniform("time", time);
            shader.SetFloatUniform("energy", energy);
            shader.SetFloatUniform("extra", extra);
            shader.SetFloatUniform("mode", (float)_light);
            if (_light == Light.Orb) shader.SetFloatUniform("heard", _heard);
            _paint.SetShader(shader);
            return _paint;
        }
        if (_plain is null || _size != (width, height))
        {
            _size = (width, height);
            _paint.SetShader(_plain = new LinearGradient(0, 0, Math.Max(1, width), 0, [.. _colors.Append(_colors[0]).Select(c => c.ToArgb())], null, Shader.TileMode.Repeat!));
        }
        _turn.SetTranslate(time * width * 0.12f % Math.Max(1, width), 0);
        _plain.SetLocalMatrix(_turn);
        return _paint;
    }
}

/// <summary>
/// A ball of light. What the microphone hears goes out from the bottom of it as waves, along both sides to the top, and it swells with
/// Cloudive's own voice. While Cloudive is thinking, two streaks of light circle around it.
/// </summary>
internal sealed class Orb(Context context) : View(context)
{
    private readonly Aurora _light = new(context, Light.Orb);
    private readonly Paint _streak = new(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Round };
    private readonly Color[] _streaks = [context.Dye(new Color(0x21, 0x91, 0xF7)), context.Dye(new Color(0x8C, 0x73, 0xFA))];
    private readonly Matrix _turned = new();
    private readonly Shader?[] _tails = new Shader?[2];
    private readonly Ripples _ripples = new();
    private readonly Android.Graphics.Path _edge = new();
    private float _level, _wanted, _lit = 1, _around, _middle;
    private bool _dim, _thinking;
    private long _last;

    /// <summary>Moves along with Cloudive talking.</summary>
    /// <param name="level">From 0 to 1.</param>
    public void SetLevel(double level)
    {
        _wanted = (float)level;
        _ripples.Hear(0, SystemClock.UptimeMillis());
    }

    /// <summary>Shows what the microphone hears.</summary>
    /// <param name="level">How loud that is, from 0 to 1.</param>
    public void Hear(double level)
    {
        _wanted = 0;
        _ripples.Hear(level, SystemClock.UptimeMillis());
    }

    /// <summary>Whether Cloudive is thinking, rather than listening or talking.</summary>
    public void SetThinking(bool on)
    {
        _thinking = on;
        Invalidate();
    }

    /// <summary>Whether it only glimmers, as while the microphone is muted.</summary>
    public void SetDim(bool on)
    {
        _dim = on;
        Invalidate();
    }

    /// <summary>Whether it's there, or on its way.</summary>
    public bool There { get; private set; }

    /// <summary>Comes down from the top of the screen, or goes back up.</summary>
    public void SetThere(bool on)
    {
        if (on == There) return;
        There = on;
        if (on)
        {
            this.Show(true);
            this.Put(Moves.Y, -Context!.Dp(120));
            this.Put(Moves.Scale, 0.5f);
            this.Put(Moves.Alpha, 0);
            this.Go(Moves.Y, 0, 220, 0.7f, 60);
            this.Go(Moves.Scale, 1, 220, 0.66f, 60);
            this.Go(Moves.Alpha, 1, 300, 1, 60);
            return;
        }
        this.Go(Moves.Y, -Context!.Dp(120), 420, 1);
        this.Go(Moves.Scale, 0.6f, 420, 1);
        this.Go(Moves.Alpha, 0, 600, 1, done: () => { if (!There) this.Show(false); });
    }

    protected override void OnDraw(Canvas canvas)
    {
        var now = SystemClock.UptimeMillis();
        _ripples.Pass(now);
        var wanted = _thinking ? 0.12f + 0.2f * MathF.Sin(now % 1_000_000 / 1000f * 4.2f) : Math.Max(_wanted, _ripples.Now * 0.5f);
        _level = Motion.Mix(_level, wanted, 1 - MathF.Exp(-Math.Min(50, now - _last) / 1000f * 12));
        _lit = Motion.On ? Motion.Mix(_lit, _dim ? 0.38f : 1, 1 - MathF.Exp(-Math.Min(50, now - _last) / 1000f * 9)) : _dim ? 0.38f : 1;
        _around = Motion.On ? Motion.Mix(_around, _thinking ? 1 : 0, 1 - MathF.Exp(-Math.Min(50, now - _last) / 1000f * 7)) : _thinking ? 1 : 0;
        _last = now;
        // There has to be space left for the streaks.
        _light.Ripple(_ripples, 1 - 0.65f * _around);
        var paint = _light.At(Width, Height, _level);
        paint.Alpha = (int)(255 * _lit);
        if (Aurora.Flows) canvas.DrawRect(0, 0, Width, Height, paint);
        else canvas.DrawPath(Edge(), paint);
        if (_around > 0.01f) Circle(canvas, now % 1_000_000 / 1000f);
        if (Motion.On) this.Again(60);
    }

    /// <summary>The ball's outline, for a phone that can't work out more than plain colors.</summary>
    private Android.Graphics.Path Edge()
    {
        const int Points = 90;
        _edge.Rewind();
        for (var i = 0; i < Points; i++)
        {
            var turn = 2 * MathF.PI * i / Points;
            var reach = Math.Min(Width, Height) * (0.3f + 0.07f * _level + 0.1f * _light.Wave(1 - Math.Abs(1 - 2f * i / Points)));
            float x = Width / 2f + reach * MathF.Sin(turn), y = Height / 2f + reach * MathF.Cos(turn);
            if (i == 0) _edge.MoveTo(x, y);
            else _edge.LineTo(x, y);
        }
        _edge.Close();
        return _edge;
    }

    /// <summary>Two streaks that chase each other around the ball, each with a tail that fades.</summary>
    private void Circle(Canvas canvas, float time)
    {
        const float Long = 140;
        float middle = Width / 2f, reach = middle * Motion.Mix(0.7f, 0.87f, _around), wide = middle * 0.055f;
        if (_middle != middle)
        {
            _middle = middle;
            for (var i = 0; i < _streaks.Length; i++)
            {
                var clear = Color.Argb(0, _streaks[i].R, _streaks[i].G, _streaks[i].B).ToArgb();
                // A little beyond its end, for how round that is.
                _tails[i] = new SweepGradient(middle, middle, [clear, _streaks[i].ToArgb(), _streaks[i].ToArgb(), clear, clear], [0, Long / 360, 0.5f, 0.51f, 1]);
            }
        }
        _streak.SetStyle(Paint.Style.Stroke);
        for (var i = 0; i < _streaks.Length; i++)
        {
            // Now a little faster, now a little slower, as if there were some thought behind it.
            var turn = Motion.On ? time * 260 % 360 + 35 * MathF.Sin(time * 2.1f) + 180 * i : 180 * i - 70;
            _turned.SetRotate(turn, middle, middle);
            _tails[i]!.SetLocalMatrix(_turned);
            _streak.SetShader(_tails[i]);
            foreach (var (more, strength) in new[] { (2.6f, 60), (1f, 255) })
            {
                _streak.StrokeWidth = wide * more;
                _streak.Alpha = (int)(strength * _around);
                canvas.DrawArc(middle - reach, Height / 2f - reach, middle + reach, Height / 2f + reach, turn, Long, false, _streak);
            }
        }
    }
}

/// <summary>Bars of light that stand in for words that are still to come.</summary>
internal sealed class Shimmer(Context context) : View(context)
{
    private static readonly float[] Lines = [0.94f, 1, 0.62f];
    private readonly Aurora _light = new(context, Light.Field);

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec) =>
        SetMeasuredDimension(MeasureSpec.GetSize(widthMeasureSpec), Context!.Dp(Lines.Length * 24 - 8));

    protected override void OnDraw(Canvas canvas)
    {
        // Not rounded, or on most phones the last bar wouldn't fit.
        float unit = Resources!.DisplayMetrics!.Density, time = SystemClock.UptimeMillis() % 100_000 / 1000f;
        var paint = _light.At(Width, Height);
        for (var i = 0; i < Lines.Length; i++)
        {
            paint.Alpha = (int)(Motion.On ? 95 + 60 * MathF.Sin(time * 3.4f - i * 0.8f) : 110);
            canvas.DrawRoundRect(0, i * 24 * unit, Width * Lines[i], (i * 24 + 14) * unit, 7 * unit, 7 * unit, paint);
        }
        paint.Alpha = 255;
        if (Motion.On) this.Again(60);
    }
}
