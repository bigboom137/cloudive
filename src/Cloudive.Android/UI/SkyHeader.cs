using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;

namespace Cloudive.UI;

/// <summary>The top of the settings page: a sky with clouds drifting over it, with the sun by day and stars by night.</summary>
internal sealed class SkyHeader : View
{
    private readonly record struct Cloud(float X, float Y, float Scale, float Speed, int Alpha);

    // The nearer a cloud is, the larger and quicker.
    private static readonly Cloud[] Clouds =
    [
        new(0.10f, 0.20f, 0.55f, 5, 90), new(0.62f, 0.12f, 0.7f, 7, 110), new(0.86f, 0.42f, 0.9f, 10, 150),
        new(0.30f, 0.60f, 1.3f, 15, 200), new(0.78f, 0.78f, 1.9f, 22, 235),
    ];
    private static readonly (float X, float Y, float Size)[] Stars =
        [(0.07f, 0.3f, 1.1f), (0.18f, 0.52f, 0.8f), (0.27f, 0.22f, 1.3f), (0.41f, 0.38f, 0.9f), (0.52f, 0.18f, 1), (0.64f, 0.46f, 1.2f), (0.93f, 0.2f, 0.9f), (0.36f, 0.66f, 0.8f), (0.56f, 0.62f, 1.1f)];

    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly Android.Graphics.Path _shape = SkyIcon.CloudShape();
    private readonly bool _day;
    private Shader? _sky, _ground;
    private float _scrolled;

    public SkyHeader(Context context) : base(context) => _day = context.Resources!.GetBoolean(Resource.Boolean.day);

    /// <summary>How far the page has been scrolled, in pixels: the clouds lag behind a little.</summary>
    public void SetScrolled(int pixels)
    {
        _scrolled = pixels;
        Invalidate();
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        var end = Context!.Paint(Resource.Color.haze);
        _sky = new LinearGradient(0, 0, 0, h, Context!.Dye(_day ? new Color(0x7C, 0xC8, 0xF7) : new Color(0x07, 0x10, 0x22)), Context!.Dye(_day ? new Color(0xD0, 0xEA, 0xFB) : new Color(0x1B, 0x33, 0x58)), Shader.TileMode.Clamp!);
        _ground = new LinearGradient(0, h * 0.62f, 0, h, Color.Argb(0, end.R, end.G, end.B), end, Shader.TileMode.Clamp!);
    }

    protected override void OnDraw(Canvas canvas)
    {
        float w = Width, h = Height, unit = Context!.Dp(1);
        var time = Motion.On ? SystemClock.UptimeMillis() % 10_000_000 / 1000f : 0;
        _paint.SetShader(_sky);
        _paint.Alpha = 255;
        canvas.DrawRect(0, 0, w, h, _paint);
        _paint.SetShader(null);

        if (_day)
        {
            float x = w * 0.82f, y = h * 0.34f + _scrolled * 0.4f;
            for (var ring = 3; ring >= 0; ring--)
            {
                _paint.Color = ring == 0 ? Color.Argb(255, 0xFF, 0xD9, 0x6B) : Color.Argb(38, 0xFF, 0xF1, 0xC0);
                canvas.DrawCircle(x, y, unit * (24 + ring * (13 + 1.5f * MathF.Sin(time * 0.9f))), _paint);
            }
        }
        else
        {
            for (var i = 0; i < Stars.Length; i++)
            {
                _paint.Color = Color.Argb((int)(150 + 90 * MathF.Sin(time * (0.8f + i * 0.13f) + i * 2)), 0xEA, 0xF2, 0xFB);
                canvas.DrawCircle(Stars[i].X * w, Stars[i].Y * h + _scrolled * 0.5f, Stars[i].Size * 1.5f * unit, _paint);
            }
        }

        _paint.Color = _day ? Color.White : Context!.Dye(new Color(0x4A, 0x6C, 0x9C));
        foreach (var cloud in Clouds)
        {
            // Off one side and in again at the other.
            var wide = 64 * cloud.Scale * unit;
            var x = (cloud.X * w + time * cloud.Speed * unit * 0.5f) % (w + wide) - wide / 2;
            canvas.Save();
            canvas.Translate(x - wide / 2, cloud.Y * h - 20 * cloud.Scale * unit + _scrolled * 0.35f / cloud.Scale);
            canvas.Scale(cloud.Scale * unit, cloud.Scale * unit);
            _paint.Alpha = _day ? cloud.Alpha : cloud.Alpha / 2;
            canvas.DrawPath(_shape, _paint);
            canvas.Restore();
        }

        _paint.SetShader(_ground);
        _paint.Alpha = 255;
        canvas.DrawRect(0, h * 0.62f, w, h, _paint);
        _paint.SetShader(null);
        if (Motion.On && _scrolled < h) this.Again();
    }
}
