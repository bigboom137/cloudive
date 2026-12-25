using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Cloudive.Native;
using Cloudive.Phone;
using Rectangle = System.Drawing.Rectangle;

namespace Cloudive.UI;

/// <summary>
/// The screen, frozen, to draw on. Circling, underlining, scribbling over or tapping something picks it out, and then its
/// corners can be dragged. Everything else dims, with light drifting over it.
/// </summary>
internal sealed class CircleView : View
{
    private enum Doing { Nothing, Drawing, Corner }

    private readonly Paint _picture = new(PaintFlags.FilterBitmap), _dim = new(), _ink = Line(), _corner = Line();
    private readonly Aurora _veil, _surge, _light;
    private readonly Android.Graphics.Path _stroke = new(), _hole = new();
    private readonly List<PointF> _points = [];
    private readonly RectF _shown = new();
    private Bitmap? _screen;
    private RectF? _part;
    private Doing _doing;
    private bool _left, _top;
    private float _there, _wantsThere, _inked, _picked, _lift, _wantsLift;
    private (float X, float Y, float Width, float Height) _speed;
    private long _last, _came;
    private int _panelTop = int.MaxValue;

    /// <summary>Told when something is picked out, or nothing is any more.</summary>
    public event Action<Rectangle?>? Picked;
    /// <summary>A finger came down on it.</summary>
    public event Action? Touched;
    private ScreenMap? _map;

    public Bitmap? Screen => _screen;
    /// <summary>What was where on it.</summary>
    public ScreenMap? Map => _map;
    public Rectangle? Part => _part is { } p ? Rectangle.FromLTRB((int)p.Left, (int)p.Top, (int)MathF.Ceiling(p.Right), (int)MathF.Ceiling(p.Bottom)) : null;

    public CircleView(Context context) : base(context)
    {
        ContentDescription = "The screen, to circle something on";
        (_veil, _surge, _light) = (new Aurora(context, Light.Veil), new Aurora(context, Light.Surge), new Aurora(context, Light.Field));
    }

    private static Paint Line()
    {
        var line = new Paint(PaintFlags.AntiAlias) { StrokeCap = Paint.Cap.Round, StrokeJoin = Paint.Join.Round, Color = Color.White };
        line.SetStyle(Paint.Style.Stroke);
        return line;
    }

    /// <param name="screen">What's on the screen now, so that it looks as if nothing has changed.</param>
    /// <param name="dimmed">How much darker the screen already is, from 0 to 1.</param>
    public void Begin(Bitmap screen, ScreenMap map, float dimmed = 0)
    {
        Forget();
        _map = map;
        (_screen, _wantsThere, _came) = (screen, 1, SystemClock.UptimeMillis());
        (_there, _last) = (Motion.On ? dimmed : 1, 0);
        Visibility = ViewStates.Visible;
        Invalidate();
    }

    /// <summary>Lets go of the picture.</summary>
    public void Forget()
    {
        _screen?.Dispose();
        (_screen, _map, _part, _doing, _lift, _wantsLift, _picked, _inked, _wantsThere) = (null, null, null, Doing.Nothing, 0, 0, 0, 0, 0);
        _points.Clear();
        _stroke.Rewind();
        Visibility = ViewStates.Gone;
    }

    /// <summary>Lights the screen up again, on its way out.</summary>
    public void Fade()
    {
        (_wantsThere, _wantsLift) = (0, 0);
        Invalidate();
    }

    /// <summary>Where the panel starts. What was picked out moves up if it would be behind it.</summary>
    public void SetPanelTop(int top)
    {
        if (_panelTop == top) return;
        _panelTop = top;
        Aim();
    }

    private void Aim()
    {
        // Not from under a finger.
        if (_doing != Doing.Nothing) return;
        var margin = Context!.Dp(24);
        _wantsLift = _part is { } part ? Math.Clamp(part.Bottom + margin - _panelTop, 0, Math.Max(0, part.Top - Context!.Dp(70))) : 0;
        Invalidate();
    }

    private void Pick(RectF part)
    {
        if (_screen is not { } screen) return;
        float least = Context!.Dp(36), x = part.CenterX(), y = part.CenterY(), wide = Math.Max(least, part.Width()) / 2, high = Math.Max(least, part.Height()) / 2;
        // It grows out of what was drawn.
        if (_part is null || _picked == 0) _shown.Set(part);
        _part = new RectF(Math.Max(0, x - wide), Math.Max(0, y - high), Math.Min(screen.Width, x + wide), Math.Min(screen.Height, y + high));
        this.Buzz(OperatingSystem.IsAndroidVersionAtLeast(30) ? FeedbackConstants.Confirm : FeedbackConstants.LongPress);
        Aim();
        Picked?.Invoke(Part);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || _screen is null || _wantsThere == 0) return false;
        float x = e.GetX(), y = e.GetY() + _lift, unit = Context!.Dp(1);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                Touched?.Invoke();
                if (_part is { } held && Math.Min(Math.Abs(x - held.Left), Math.Abs(x - held.Right)) < 30 * unit && Math.Min(Math.Abs(y - held.Top), Math.Abs(y - held.Bottom)) < 30 * unit)
                {
                    (_doing, _left, _top) = (Doing.Corner, Math.Abs(x - held.Left) < Math.Abs(x - held.Right), Math.Abs(y - held.Top) < Math.Abs(y - held.Bottom));
                    this.Buzz(FeedbackConstants.ClockTick);
                    break;
                }
                _doing = Doing.Drawing;
                _inked = 1;
                _points.Clear();
                _stroke.Rewind();
                _stroke.MoveTo(x, y);
                _points.Add(new PointF(x, y));
                break;

            case MotionEventActions.Move when _doing == Doing.Drawing:
                for (var i = 0; i < e.HistorySize; i++) Draw(e.GetHistoricalX(i), e.GetHistoricalY(i) + _lift);
                Draw(x, y);
                break;

            case MotionEventActions.Move when _doing == Doing.Corner && _part is { } part:
                var least = 36 * unit;
                if (_left) part.Left = Math.Clamp(x, 0, Math.Max(0, part.Right - least));
                else part.Right = Math.Clamp(x, Math.Min(_screen.Width, part.Left + least), _screen.Width);
                if (_top) part.Top = Math.Clamp(y, 0, Math.Max(0, part.Bottom - least));
                else part.Bottom = Math.Clamp(y, Math.Min(_screen.Height, part.Top + least), _screen.Height);
                _shown.Set(part);
                break;

            case MotionEventActions.Up when _doing == Doing.Corner:
                _doing = Doing.Nothing;
                Aim();
                Picked?.Invoke(Part);
                break;

            case MotionEventActions.Up when _doing == Doing.Drawing:
                _doing = Doing.Nothing;
                Finish();
                break;

            case MotionEventActions.Cancel or MotionEventActions.PointerDown:
                _doing = Doing.Nothing;
                break;
        }
        Invalidate();
        return true;
    }

    private void Draw(float x, float y)
    {
        var last = _points[^1];
        if (Math.Abs(x - last.X) + Math.Abs(y - last.Y) < 3) return;
        // Through the middles, which makes it round.
        _stroke.QuadTo(last.X, last.Y, (last.X + x) / 2, (last.Y + y) / 2);
        _points.Add(new PointF(x, y));
    }

    /// <summary>How far a finger has to go for it to be drawing, in dp. Anything less is a tap.</summary>
    public const int Drawn = 24;

    private void Finish()
    {
        float left = _points.Min(p => p.X), right = _points.Max(p => p.X), top = _points.Min(p => p.Y), bottom = _points.Max(p => p.Y), unit = Context!.Dp(1);
        if (right - left > Drawn * unit || bottom - top > Drawn * unit)
        {
            _picked = 0;
            // A line under or through some words is about the words.
            var flat = bottom - top < 30 * unit;
            Pick(flat ? new RectF(left - 6 * unit, top - 26 * unit, right + 6 * unit, bottom + 10 * unit) : new RectF(left, top, right, bottom));
            return;
        }
        var at = new Px((int)_points[0].X, (int)_points[0].Y);
        var box = _map?.BoxAt(at, new Rectangle(0, 0, _screen!.Width, _screen.Height));
        _picked = 0;
        var margin = 6 * unit;
        Pick(box is { } b ? new RectF(b.Left - margin, b.Top - margin, b.Right + margin, b.Bottom + margin) : new RectF(at.X - 80 * unit, at.Y - 80 * unit, at.X + 80 * unit, at.Y + 80 * unit));
    }

    private static float Pull(float at, float to, ref float speed, float passed, float stiffness, float damping)
    {
        if (!Motion.On) return to;
        speed += (stiffness * (to - at) - 2 * damping * MathF.Sqrt(stiffness) * speed) * passed;
        return at + speed * passed;
    }

    protected override void OnDraw(Canvas canvas)
    {
        if (_screen is not { } screen) return;
        var now = SystemClock.UptimeMillis();
        var passed = _last == 0 ? 0 : Math.Min(0.032f, (now - _last) / 1000f);
        _last = now;
        float unit = Context!.Dp(1), share = Motion.On ? 1 - MathF.Exp(-passed * 9) : 1;
        _there = Motion.Mix(_there, _wantsThere, share);
        _lift = Motion.Mix(_lift, _wantsLift, share);
        _picked = Motion.Mix(_picked, _part is null ? 0 : 1, share);
        if (_doing != Doing.Drawing) _inked = Motion.Mix(_inked, 0, share * 0.7f);
        if (_part is { } part && _doing != Doing.Corner)
        {
            _shown.Left = Pull(_shown.Left, part.Left, ref _speed.X, passed, 420, 0.72f);
            _shown.Top = Pull(_shown.Top, part.Top, ref _speed.Y, passed, 420, 0.72f);
            _shown.Right = Pull(_shown.Right, part.Right, ref _speed.Width, passed, 420, 0.72f);
            _shown.Bottom = Pull(_shown.Bottom, part.Bottom, ref _speed.Height, passed, 420, 0.72f);
        }

        canvas.DrawColor(Color.Black);
        canvas.Save();
        canvas.Translate(0, -_lift);
        canvas.DrawBitmap(screen, 0, 0, _picture);

        // Everything but what was picked out.
        canvas.Save();
        var round = Math.Min(20 * unit, Math.Min(_shown.Width(), _shown.Height()) / 4);
        if (_part is not null)
        {
            _hole.Rewind();
            _hole.AddRoundRect(_shown, round, round, Android.Graphics.Path.Direction.Cw!);
            canvas.ClipOutPath(_hole);
        }
        _dim.Color = Color.Argb((int)((70 + 70 * _picked) * _there), 4, 12, 26);
        canvas.DrawRect(0, 0, Width, Height + _lift, _dim);
        if (Aurora.Flows) canvas.DrawRect(0, 0, Width, Height + _lift, _veil.At(Width, Height, 0, _there * (_part is null ? 1.5f : 0.9f)));
        canvas.Restore();

        if (_part is not null && _picked > 0.01f) DrawCorners(canvas, round, unit);
        if (_inked > 0.01f && _points.Count > 1) DrawInk(canvas, unit);
        canvas.Restore();

        // A wave of light goes up it once.
        var way = (now - _came) / 900f;
        if (Aurora.Flows && Motion.On && _wantsThere > 0 && way < 1) canvas.DrawRect(0, 0, Width, Height, _surge.At(Width, Height, 0.55f * (1 - way * way), Motion.Settle.GetInterpolation(way) * 1.1f));
        if (Motion.On) PostInvalidateOnAnimation();
    }

    private void DrawInk(Canvas canvas, float unit)
    {
        // Dabs of light around a white line.
        var light = _light.At(Width, Height);
        light.SetStyle(Paint.Style.Stroke);
        light.StrokeCap = Paint.Cap.Round;
        light.StrokeJoin = Paint.Join.Round;
        foreach (var (wide, strength) in new[] { (24f, 45), (15f, 105), (10f, 235) })
        {
            light.StrokeWidth = wide * unit;
            light.Alpha = (int)(strength * _inked);
            canvas.DrawPath(_stroke, light);
        }
        _ink.StrokeWidth = 4.5f * unit;
        _ink.Alpha = (int)(255 * _inked);
        canvas.DrawPath(_stroke, _ink);
    }

    private void DrawCorners(Canvas canvas, float round, float unit)
    {
        var light = _light.At(Width, Height);
        light.SetStyle(Paint.Style.Stroke);
        light.StrokeWidth = 1.6f * unit;
        light.Alpha = (int)(210 * _picked);
        canvas.DrawRoundRect(_shown, round, round, light);

        _corner.StrokeWidth = 4.5f * unit;
        _corner.Alpha = (int)(255 * _picked);
        // With a gap between them, however small it is.
        var arm = Math.Clamp(Math.Min(_shown.Width(), _shown.Height()) / 2 - round - 7 * unit, 0, 14 * unit);
        for (var i = 0; i < 4; i++)
        {
            bool left = i % 2 == 0, top = i < 2;
            float x = left ? _shown.Left : _shown.Right, y = top ? _shown.Top : _shown.Bottom, across = left ? 1 : -1, down = top ? 1 : -1;
            _hole.Rewind();
            _hole.MoveTo(x, y + down * (round + arm));
            _hole.LineTo(x, y + down * round);
            _hole.QuadTo(x, y, x + across * round, y);
            _hole.LineTo(x + across * (round + arm), y);
            canvas.DrawPath(_hole, _corner);
        }
    }
}
