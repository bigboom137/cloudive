using Android.Animation;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>
/// A rounded panel that grows and shrinks to fit what's in it, instead of jumping. It takes the larger of the two sizes
/// while it does, because a window can't change size smoothly.
/// </summary>
internal sealed class Morph : FrameLayout
{
    private readonly bool _fromBottom;
    private bool _full;
    private readonly float _roundest;
    private readonly int _room;
    private readonly Paint _fill = new(PaintFlags.AntiAlias), _edge = new(PaintFlags.AntiAlias);
    private readonly Android.Graphics.Path _shape = new();
    private readonly RectF _bounds = new();
    private float _width, _height;
    private int _toWidth, _toHeight;
    private ValueAnimator? _run;
    private readonly Aurora _light;
    private float _lit;
    private bool _wantsLight;
    private VelocityTracker? _pull;
    private float _fromX, _fromY;
    private bool _pulling;

    /// <summary>Told how far down it's being pulled. While this is null it can't be.</summary>
    public Action<float>? Pulled { get; set; }
    /// <summary>Whether what's in it stays with its upper edge while it grows, rather than with where it will be.</summary>
    public bool TopFirst { get; set; }
    /// <summary>Whether it can be pulled up as well right now.</summary>
    public Func<bool>? Rises { get; set; }
    /// <summary>Told how fast it was going when it was let go of.</summary>
    public Action<float>? LetGo { get; set; }

    /// <param name="roundest">How round its corners are, in pixels, if it's tall enough for that.</param>
    /// <param name="fromBottom">Whether its lower edge stays put, rather than its upper one.</param>
    /// <param name="full">Whether it's as wide as it may be.</param>
    public Morph(Context context, View content, int roundest, bool fromBottom, bool full) : base(context)
    {
        (_fromBottom, _full, _roundest, _room) = (fromBottom, full, roundest, context.Dp(14));
        _light = new Aurora(context, Light.Field);
        _fill.Color = context.Paint(Resource.Color.surface);
        _edge.SetStyle(Paint.Style.Stroke);
        SetEdge(Resource.Color.line, 1);
        AddView(content);
        SetClipChildren(false);
        Elevation = context.Dp(9);
        OutlineProvider = new Outliner(this);
    }

    /// <summary>Whether it's as wide as it may be, rather than only as wide as what's in it.</summary>
    public void SetFull(bool on)
    {
        if (_full == on) return;
        _full = on;
        RequestLayout();
    }

    /// <summary>The space around it, which its shadow needs.</summary>
    public int Room => _room;

    public void SetEdge(int color, double width)
    {
        _edge.Color = Context!.Paint(color);
        _edge.StrokeWidth = Context!.Dp(width);
        Invalidate();
    }

    /// <summary>Whether light runs around its edge, as it does while something is going on.</summary>
    public void SetLight(bool on)
    {
        _wantsLight = on;
        Invalidate();
    }

    // ----- pulling it down

    public override bool OnInterceptTouchEvent(MotionEvent? e)
    {
        if (Pulled is null || e is null) return false;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                (_fromX, _fromY, _pulling) = (e.RawX, e.RawY, false);
                _pull?.Recycle();
                _pull = VelocityTracker.Obtain();
                Track(e);
                break;
            case MotionEventActions.Move:
                Track(e);
                float down = e.RawY - _fromY, across = Math.Abs(e.RawX - _fromX);
                var far = Math.Abs(down);
                _pulling = far > ViewConfiguration.Get(Context!)!.ScaledTouchSlop && far > across * 1.4f && (down > 0 || Rises?.Invoke() == true) && !Scrolls(this, e.RawX, e.RawY, down > 0 ? -1 : 1);
                // On a busy phone, this can be the only one before the finger is gone again.
                if (_pulling) Pulled(down);
                break;
        }
        return _pulling;
    }

    /// <summary>The panel moves with the finger, so only where that is on the screen says how fast it's going.</summary>
    private void Track(MotionEvent e)
    {
        var there = MotionEvent.Obtain(e)!;
        there.SetLocation(e.RawX, e.RawY);
        _pull?.AddMovement(there);
        there.Recycle();
    }

    /// <summary>Whether there's something under the finger that would rather scroll that way itself.</summary>
    private static bool Scrolls(View view, float x, float y, int way)
    {
        var at = new int[2];
        view.GetLocationOnScreen(at);
        if (view.Visibility != ViewStates.Visible || x < at[0] || y < at[1] || x > at[0] + view.Width || y > at[1] + view.Height) return false;
        if (view is ScrollView or EditText && view.CanScrollVertically(way)) return true;
        if (view is not ViewGroup group) return false;
        for (var i = 0; i < group.ChildCount; i++) if (Scrolls(group.GetChildAt(i)!, x, y, way)) return true;
        return false;
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (Pulled is null || e is null) return base.OnTouchEvent(e);
        Track(e);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Move:
                if (!_pulling && (e.RawY - _fromY > ViewConfiguration.Get(Context!)!.ScaledTouchSlop || Rises?.Invoke() == true && _fromY - e.RawY > ViewConfiguration.Get(Context!)!.ScaledTouchSlop)) (_pulling, _fromY) = (true, e.RawY);
                if (_pulling) Pulled(e.RawY - _fromY);
                break;
            case MotionEventActions.Up or MotionEventActions.Cancel:
                _pull?.ComputeCurrentVelocity(1000);
                if (_pulling && e.ActionMasked == MotionEventActions.Up) Pulled(e.RawY - _fromY);
                if (_pulling) LetGo?.Invoke(e.ActionMasked == MotionEventActions.Cancel ? 0 : _pull?.YVelocity ?? 0);
                _pull?.Recycle();
                (_pull, _pulling) = (null, false);
                break;
        }
        return true;
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int widest = MeasureSpec.GetSize(widthMeasureSpec) - 2 * _room, tallest = MeasureSpec.GetSize(heightMeasureSpec) - 2 * _room;
        var content = GetChildAt(0)!;
        // Android first tries a window that's only so wide, and makes it wider only if it's told that isn't enough.
        var cramped = false;
        if (!_full)
        {
            content.Measure(MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified), MeasureSpec.MakeMeasureSpec(tallest, MeasureSpecMode.AtMost));
            cramped = content.MeasuredWidth > widest;
        }
        content.Measure(MeasureSpec.MakeMeasureSpec(widest, _full ? MeasureSpecMode.Exactly : MeasureSpecMode.AtMost), MeasureSpec.MakeMeasureSpec(tallest, MeasureSpecMode.AtMost));
        // The size it's tried out in isn't one to move to, unless there's nothing wider left to try.
        if (!cramped || widest + 2 * _room >= Resources!.DisplayMetrics!.WidthPixels) Aim(content.MeasuredWidth, content.MeasuredHeight);
        SetMeasuredDimension(Math.Max(_toWidth, (int)MathF.Ceiling(_width)) + 2 * _room | (cramped ? MeasuredStateTooSmall : 0), Math.Max(_toHeight, (int)MathF.Ceiling(_height)) + 2 * _room);
    }

    private void Aim(int width, int height)
    {
        if ((width, height) == (_toWidth, _toHeight)) return;
        (_toWidth, _toHeight) = (width, height);
        Halt();
        if (_width == 0 || !IsAttachedToWindow || !Motion.On)
        {
            (_width, _height) = (width, height);
            return;
        }
        var (fromWidth, fromHeight) = (_width, _height);
        _run = Motion.Run(Motion.In, Motion.Spring, share =>
        {
            (_width, _height) = (Motion.Mix(fromWidth, _toWidth, share), Motion.Mix(fromHeight, _toHeight, share));
            Invalidate();
            InvalidateOutline();
        }, () => { if (_run is not null) Post(RequestLayout); });
    }

    private void Halt()
    {
        // Being cut short counts as an end too, which would otherwise ask for yet another layout.
        var run = _run;
        _run = null;
        run?.Cancel();
    }

    /// <summary>The next size is taken on at once, as when it's about to come into view.</summary>
    public void Forget()
    {
        Halt();
        (_width, _height, _toWidth, _toHeight) = (0, 0, 0, 0);
        RequestLayout();
    }

    protected override void OnLayout(bool changed, int left, int top, int right, int bottom)
    {
        var content = GetChildAt(0)!;
        int width = right - left, height = bottom - top, x = (width - content.MeasuredWidth) / 2;
        var y = _fromBottom ? height - _room - content.MeasuredHeight : _room;
        content.Layout(x, y, x + content.MeasuredWidth, y + content.MeasuredHeight);
        InvalidateOutline();
    }

    private void Bound()
    {
        var x = (Width - _width) / 2;
        if (_fromBottom) _bounds.Set(x, Height - _room - _height, x + _width, Height - _room);
        else _bounds.Set(x, _room, x + _width, _room + _height);
    }

    private float Radius => Math.Min(_roundest, _bounds.Height() / 2);

    protected override void DispatchDraw(Canvas canvas)
    {
        Bound();
        _shape.Rewind();
        _shape.AddRoundRect(_bounds, Radius, Radius, Android.Graphics.Path.Direction.Cw!);
        canvas.DrawPath(_shape, _fill);
        canvas.Save();
        canvas.ClipPath(_shape);
        if (TopFirst) canvas.Translate(0, _bounds.Top - GetChildAt(0)!.Top);
        base.DispatchDraw(canvas);
        canvas.Restore();
        _lit = Motion.On ? Motion.Mix(_lit, _wantsLight ? 1 : 0, 0.12f) : _wantsLight ? 1 : 0;
        if (_lit < 0.99f) canvas.DrawPath(_shape, _edge);
        if (_lit < 0.01f) return;
        var light = _light.At(Width, Height);
        light.SetStyle(Paint.Style.Stroke);
        // A soft one that spreads outwards, and a sharp one on the edge itself.
        foreach (var (wide, strength) in Halo)
        {
            light.StrokeWidth = Context!.Dp(1) * wide;
            light.Alpha = (int)(strength * _lit);
            canvas.DrawPath(_shape, light);
        }
        if (Motion.On) this.Again(60);
    }

    private static readonly (float Wide, int Strength)[] Halo = [(15, 16), (10, 26), (6, 48), (2.4f, 255)];

    private sealed class Outliner(Morph panel) : ViewOutlineProvider
    {
        public override void GetOutline(View? view, Outline? outline)
        {
            panel.Bound();
            outline?.SetRoundRect((int)panel._bounds.Left, (int)panel._bounds.Top, (int)panel._bounds.Right, (int)panel._bounds.Bottom, panel.Radius);
        }
    }
}
