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
        uniform float3 voice;
        uniform float phase;
        uniform float shape;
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
                // Right at the middle, some phones have the two ends of the turn not meet, which shows as a line.
                float turn = atan(abs(u.y) < 0.0001 ? 0.0001 : u.y, u.x);
                float sway = 0.018 + 0.04 * energy;
                float rim = 0.60 + 0.12 * energy + sway * sin(turn * 2.0 + time * 1.3) + sway * 0.7 * sin(turn * 3.0 - time * 1.9);
                rim += voice.x * (shape > 1.5 ? 0.20 + 0.015 * sin(turn * 3.0 + phase) + 0.012 * sin(turn * 2.0 - phase * 1.4) : -0.05);
                float body = 1.0 - smoothstep(rim - 0.03, rim + 0.01, r);
                float halo = exp(-max(r - rim, 0.0) * (8.0 - 3.0 * voice.x)) * (0.35 + 0.3 * energy + 0.25 * voice.x) * (1.0 - smoothstep(0.8, 1.0, r));
                c = flow(u * 0.8 + float2(time * 0.13, -time * 0.1));
                // The veils or rings, from the one at the back to the one at the front, and then the ball over them. Not worked out where nothing shows of them.
                float4 all = float4(clamp(c, 0.0, 1.0) * halo, halo);
                if (shape < 1.5 && body < 1.0 && voice.x + voice.y + voice.z > 0.001) {
                    for (int i = 0; i < 3; i++) {
                        float k = float(i);
                        float v = i == 0 ? voice.z : (i == 1 ? voice.y : voice.x);
                        float way = i == 1 ? -phase : phase;
                        float edge = rim - 0.01 + v * (0.40 - 0.09 * k) * (0.60 + 0.27 * sin(turn * (2.0 + k) + way + k * 2.1) + 0.13 * sin(turn * (3.0 + k) - way * 1.4 + k * 4.7));
                        float near = clamp((r - rim) / max(edge - rim, 0.02), 0.0, 1.0);
                        float thick = (1.0 - smoothstep(edge - 0.035, edge + 0.012, r)) * (0.42 + 0.36 * near * near) * smoothstep(0.0, 0.3, v);
                        if (shape > 0.5) {
                            edge = rim + v * (0.35 - 0.11 * k) * (1.0 + 0.05 * sin(turn * (2.0 + k) + way));
                            float off = (r - edge) / 0.016;
                            near = 0.6;
                            thick = (exp(-off * off) * (0.6 + 0.15 * k) + 0.25 * exp(-abs(r - edge) * 24.0)) * smoothstep(0.0, 0.3, v) * (1.0 - smoothstep(0.94, 1.0, r));
                        }
                        float3 tint = i == 0 ? dusk : (i == 1 ? sky : sea);
                        tint = mix(tint, flow(u * 1.3 + float2(k * 1.7, time * 0.2)), 0.35) + 0.22 * near * near;
                        all = float4(clamp(tint, 0.0, 1.0) * thick, thick) + all * (1.0 - thick);
                    }
                }
                c += 0.38 * (1.0 - smoothstep(0.0, 0.62, length(u - float2(-0.2, -0.26))));
                c -= 0.10 * smoothstep(rim - 0.35, rim, r);
                c += 0.26 * voice.x * smoothstep(rim - 0.22, rim, r);
                return half4(float4(clamp(c, 0.0, 1.0) * body, body) + all * (1.0 - body));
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
    /// <summary>How far each veil around a ball is open, from the one at the back to the one at the front.</summary>
    private readonly float[] _open = new float[Veils];
    private readonly BallMoves _moves;
    private float _phase;

    /// <summary>How many veils of light open around a ball.</summary>
    public const int Veils = 3;

    /// <summary>Opens the veils of light around a ball as far as somebody is loud. The ones further back follow a moment later.</summary>
    /// <param name="strength">From 0 for not at all to 1.</param>
    /// <param name="phase">How far they have turned.</param>
    public void Open(Ripples ripples, float strength, float phase)
    {
        for (var i = 0; i < Veils; i++) _open[i] = _moves.For(ripples.Ago(1 - i / (Veils - 1f))) * strength;
        _phase = phase;
    }

    /// <summary>How far the ball itself swells there, where 1 is from the middle to the side of the view.</summary>
    public float Swell(float turn) => _moves.Shape == BallShape.Swells ? _open[^1] * (0.20f + 0.015f * MathF.Sin(turn * 3 + _phase) + 0.012f * MathF.Sin(turn * 2 - _phase * 1.4f)) : 0;

    /// <summary>How far a veil or ring reaches beyond the ball, as the graphics chip works it out as well, where 1 is from the middle to the side of the view.</summary>
    /// <param name="veil">From 0 for the one at the back.</param>
    /// <param name="turn">Which way from the middle.</param>
    public float Reach(int veil, float turn)
    {
        var way = veil == 1 ? -_phase : _phase;
        if (_moves.Shape == BallShape.Rings) return _open[veil] * (0.35f - 0.11f * veil) * (1 + 0.05f * MathF.Sin(turn * (2 + veil) + way));
        return _open[veil] * (0.40f - 0.09f * veil) * (0.60f + 0.27f * MathF.Sin(turn * (2 + veil) + way + veil * 2.1f) + 0.13f * MathF.Sin(turn * (3 + veil) - way * 1.4f + veil * 4.7f));
    }

    public Aurora(Context context, Light light)
    {
        _light = light;
        _moves = context.BallMoves();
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
            shader.SetFloatUniform("voice", _open[2], _open[1], _open[0]);
            shader.SetFloatUniform("phase", _phase);
            shader.SetFloatUniform("shape", (float)_moves.Shape);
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
/// A ball of light. While the microphone hears a voice, veils of light open around it, as far as that is loud, or whatever the
/// person has it do instead. It swells with Cloudive's own voice. While Cloudive is thinking, two streaks of light circle around it.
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
    private float _level, _wanted, _lit = 1, _around, _middle, _phase;
    private readonly float _speed = context.BallMoves().Speed / 100f;
    private bool _dim, _thinking;
    private long _last;

    /// <summary>Whether it moves as if somebody was talking to it, to show what that looks like.</summary>
    public bool Pretends { get; init; }
    // How loud somebody is as they say a sentence, and then wait a little.
    private static readonly float[] Sentence = [0.1f, 0.6f, 0.9f, 0.5f, 0.2f, 0.65f, 0.8f, 0.3f, 0.15f, 0.55f, 1, 0.85f, 0.4f, 0.2f, 0.7f, 0.45f, 0.1f, 0, 0, 0, 0, 0, 0, 0];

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
        if (Pretends) _ripples.Hear(Sentence[now / 90 % Sentence.Length], now);
        _ripples.Pass(now);
        var wanted = _thinking ? 0.12f + 0.2f * MathF.Sin(now % 1_000_000 / 1000f * 4.2f) : _wanted;
        _level = Motion.Mix(_level, wanted, 1 - MathF.Exp(-Math.Min(50, now - _last) / 1000f * 12));
        _lit = Motion.On ? Motion.Mix(_lit, _dim ? 0.38f : 1, 1 - MathF.Exp(-Math.Min(50, now - _last) / 1000f * 9)) : _dim ? 0.38f : 1;
        _around = Motion.On ? Motion.Mix(_around, _thinking ? 1 : 0, 1 - MathF.Exp(-Math.Min(50, now - _last) / 1000f * 7)) : _thinking ? 1 : 0;
        // They turn faster while there's a voice. Both of the ways they turn come out even after this many rounds.
        _phase = (_phase + Math.Min(50, now - _last) / 1000f * _speed * (1.1f + 3.2f * _ripples.Now)) % (10 * MathF.PI);
        _last = now;
        // There has to be space left for the streaks. Without animations nothing would close the veils again.
        _light.Open(_ripples, Motion.On ? 1 - 0.65f * _around : 0, _phase);
        var paint = _light.At(Width, Height, _level);
        paint.Alpha = (int)(255 * _lit);
        if (Aurora.Flows) canvas.DrawRect(0, 0, Width, Height, paint);
        else
        {
            var shape = Context!.BallMoves().Shape;
            if (shape == BallShape.Rings) paint.SetStyle(Paint.Style.Stroke);
            paint.StrokeWidth = Width * 0.012f;
            for (var i = 0; i < Aurora.Veils && shape is BallShape.Veils or BallShape.Rings; i++)
            {
                paint.Alpha = (int)((shape == BallShape.Rings ? 170 : 80) * _lit);
                canvas.DrawPath(Edge(i), paint);
            }
            paint.SetStyle(Paint.Style.Fill);
            paint.Alpha = (int)(255 * _lit);
            canvas.DrawPath(Edge(), paint);
        }
        if (_around > 0.01f) Circle(canvas, now % 1_000_000 / 1000f);
        if (Motion.On) this.Again(60);
    }

    /// <summary>The outline of the ball or of a veil around it, for a phone that can't work out more than plain colors.</summary>
    private Android.Graphics.Path Edge(int? veil = null)
    {
        const int Points = 90;
        _edge.Rewind();
        for (var i = 0; i < Points; i++)
        {
            var turn = 2 * MathF.PI * i / Points;
            var reach = Math.Min(Width, Height) * (0.3f + 0.07f * _level + (veil is { } which ? _light.Reach(which, turn) / 2 : _light.Swell(turn) / 2));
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
