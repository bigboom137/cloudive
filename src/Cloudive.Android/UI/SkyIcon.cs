using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;

namespace Cloudive.UI;

internal enum Weather { Calm, Windy, Racing, Sunny }

/// <summary>
/// The same icon as on Windows, drawn afresh for every frame so that one kind of weather turns into the next: wind
/// while the AI thinks, a racing cloud while it acts, and the sun when it's the person's turn.
/// </summary>
internal sealed class SkyIcon : View
{
    // Everything is drawn on a square this wide.
    private const float Size = 64;

    private readonly Paint _fill = new(PaintFlags.AntiAlias), _line = new(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Round, StrokeJoin = Paint.Join.Round };
    private readonly Android.Graphics.Path _cloudShape = CloudShape(), _part = new();
    private readonly PathMeasure[] _gusts;
    private readonly Shader _cloudShade;
    private readonly Color _sunColor, _windColor;
    private Weather _weather;
    private float _wind, _trail, _sun, _level, _wantedLevel, _time;
    private long _last, _changed;

    public SkyIcon(Context context) : base(context)
    {
        (_sunColor, _windColor) = (context.Paint(Resource.Color.sun), context.Paint(Resource.Color.sky_bright));
        // Otherwise the curls of the wind get filled in.
        _line.SetStyle(Paint.Style.Stroke);
        _cloudShade = new LinearGradient(0, 16, 0, 48, context.Paint(Resource.Color.cloud_top), context.Paint(Resource.Color.cloud_bottom), Shader.TileMode.Clamp!);
        _gusts = [Gust(6, 25, 34, 8.5f, up: true), Gust(6, 36, 47, 9, up: false), Gust(12, 47, 24, 6, up: false)];
    }

    public static Android.Graphics.Path CloudShape()
    {
        var shape = new Android.Graphics.Path();
        var clockwise = Android.Graphics.Path.Direction.Cw!;
        shape.AddCircle(18.7f, 37.5f, 10.5f, clockwise);
        shape.AddCircle(32.1f, 30.8f, 14.5f, clockwise);
        shape.AddCircle(45.6f, 37.1f, 11, clockwise);
        shape.AddRect(18.7f, 28, 45.6f, 48, clockwise);
        return shape;
    }

    /// <summary>A line that curls up at its end.</summary>
    private static PathMeasure Gust(float x, float y, float end, float radius, bool up)
    {
        var line = new Android.Graphics.Path();
        line.MoveTo(x, y);
        line.LineTo(end, y);
        if (up) line.ArcTo(new RectF(end - radius, y - 2 * radius, end + radius, y), 90, -270);
        else line.ArcTo(new RectF(end - radius, y, end + radius, y + 2 * radius), 270, 270);
        return new PathMeasure(line, false);
    }

    public void Show(Weather weather)
    {
        if (_weather != weather) _changed = SystemClock.UptimeMillis();
        _weather = weather;
        PostInvalidateOnAnimation();
    }

    /// <summary>Swells with how loud the person is, from 0 to 1.</summary>
    public void SetLevel(double level) => _wantedLevel = (float)level;

    protected override void OnDraw(Canvas canvas)
    {
        var now = SystemClock.UptimeMillis();
        var passed = _last == 0 ? 0 : Math.Min(0.05f, (now - _last) / 1000f);
        _last = now;
        _time += passed;
        var still = !Motion.On;
        // The first time, there's nothing to change from.
        var share = still || passed == 0 && _time == 0 ? 1 : 1 - MathF.Exp(-passed * 8);
        _wind = Motion.Mix(_wind, _weather == Weather.Windy ? 1 : 0, share);
        _trail = Motion.Mix(_trail, _weather == Weather.Racing ? 1 : 0, share);
        _sun = Motion.Mix(_sun, _weather == Weather.Sunny ? 1 : 0, share);
        _level = Motion.Mix(_level, _wantedLevel, still ? 1 : 1 - MathF.Exp(-passed * 14));

        canvas.Save();
        canvas.Scale(Width / Size, Height / Size);
        if (_sun > 0.01f) DrawSun(canvas);
        if (_trail > 0.01f) DrawTrail(canvas, still);
        if (_wind < 0.99f) DrawCloud(canvas);
        if (_wind > 0.01f) DrawWind(canvas, still);
        canvas.Restore();
        if (still) return;
        if (now - _changed < 600 || _level > 0.02f) PostInvalidateOnAnimation();
        else this.Again();
    }

    private void DrawCloud(Canvas canvas)
    {
        var there = 1 - _wind;
        canvas.Save();
        // It bobs, and hurries when it's racing.
        canvas.Translate(MathF.Sin(_time * (1.1f + 5 * _trail)) * (0.9f + _trail), MathF.Sin(_time * 1.7f) * 1.3f - 5 * _trail + 2.5f * _sun);
        var scale = (0.72f + 0.28f * there) * (1 + 0.16f * _level);
        canvas.Scale(scale, scale, Size / 2, 38);
        _fill.SetShader(_cloudShade);
        _fill.Alpha = (int)(255 * there);
        canvas.DrawPath(_cloudShape, _fill);
        canvas.Restore();
    }

    private void DrawSun(Canvas canvas)
    {
        // Comes up from behind the cloud.
        float x = 45, y = 20 + (1 - _sun) * 22, radius = 10 * _sun;
        _fill.SetShader(null);
        _fill.Color = _sunColor;
        _fill.Alpha = (int)(255 * _sun);
        canvas.DrawCircle(x, y, radius, _fill);
        _line.Color = _sunColor;
        _line.Alpha = (int)(255 * _sun);
        _line.StrokeWidth = 3.2f;
        canvas.Save();
        canvas.Rotate(_time * 24, x, y);
        for (var ray = 0; ray < 8; ray++)
        {
            canvas.DrawLine(x, y - radius - 3.6f, x, y - radius - 3.6f - 2.6f * _sun, _line);
            canvas.Rotate(45, x, y);
        }
        canvas.Restore();
    }

    private void DrawTrail(Canvas canvas, bool still)
    {
        _line.Color = _windColor;
        _line.StrokeWidth = 4.6f;
        for (var i = 0; i < 3; i++)
        {
            var way = still ? 0.5f : (_time * 1.7f + i * 0.37f) % 1;
            var x = 58 - way * 50;
            _line.Alpha = (int)(255 * _trail * MathF.Sin(way * MathF.PI));
            canvas.DrawLine(x, 50 + i % 2 * 8, x + 15, 50 + i % 2 * 8, _line);
        }
    }

    private void DrawWind(Canvas canvas, bool still)
    {
        _line.Color = _windColor;
        _line.StrokeWidth = 5;
        canvas.Save();
        // As wide as the cloud, and with its middle in the same place, so that the icon doesn't jump.
        canvas.Translate(5.1f, 2.6f);
        canvas.Scale(0.88f, 0.88f);
        for (var i = 0; i < _gusts.Length; i++)
        {
            // Each gust blows in along its line, curls, and is gone again.
            var way = still ? 1 : (_time * 0.85f + 0.55f + i * 0.21f) % 1 * 1.75f;
            var (from, to) = (Math.Clamp(way - 0.75f, 0, 1), Math.Clamp(way, 0, 1));
            if (to - from < 0.02f) continue;
            _part.Rewind();
            _gusts[i].GetSegment(from * _gusts[i].Length, to * _gusts[i].Length, _part, true);
            _line.Alpha = (int)(255 * _wind);
            canvas.DrawPath(_part, _line);
        }
        canvas.Restore();
    }
}

/// <summary>A few bars that move with the person's voice, and barely stir while it's quiet.</summary>
internal sealed class Wave : View
{
    private static readonly float[] Shape = [0.5f, 0.8f, 1, 0.72f, 0.45f];
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private float _level, _wanted;
    private long _last;

    public Wave(Context context) : base(context) => _paint.Color = context.Paint(Resource.Color.sky_bright);

    public void SetLevel(double level) => _wanted = (float)level;

    protected override void OnDraw(Canvas canvas)
    {
        var now = SystemClock.UptimeMillis();
        _level = Motion.Mix(_level, _wanted, 1 - MathF.Exp(-Math.Min(50, now - _last) / 1000f * 16));
        _last = now;
        float bar = Width / (Shape.Length * 2f - 1), middle = Height / 2f, seconds = now % 100_000 / 1000f;
        for (var i = 0; i < Shape.Length; i++)
        {
            var sway = Motion.On ? 0.5f + 0.5f * MathF.Sin(seconds * 9 + i * 1.3f) : 0.5f;
            var tall = Math.Max(bar, Height * Shape[i] * (0.16f + 0.1f * sway + _level * (0.5f + 0.34f * sway))) / 2;
            canvas.DrawRoundRect(i * 2 * bar, middle - tall, i * 2 * bar + bar, middle + tall, bar / 2, bar / 2, _paint);
        }
        this.Again(60);
    }
}
