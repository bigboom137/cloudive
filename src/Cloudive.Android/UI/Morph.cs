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
    private readonly bool _fromBottom, _full;
    private readonly float _roundest;
    private readonly int _room;
    private readonly Paint _fill = new(PaintFlags.AntiAlias), _edge = new(PaintFlags.AntiAlias);
    private readonly Android.Graphics.Path _shape = new();
    private readonly RectF _bounds = new();
    private float _width, _height;
    private int _toWidth, _toHeight;
    private ValueAnimator? _run;

    /// <param name="fromBottom">Whether its lower edge stays put, rather than its upper one.</param>
    /// <param name="full">Whether it's as wide as it may be.</param>
    public Morph(Context context, View content, double roundest, bool fromBottom, bool full) : base(context)
    {
        (_fromBottom, _full, _roundest, _room) = (fromBottom, full, context.Dp(roundest), context.Dp(14));
        _fill.Color = context.Paint(Resource.Color.surface);
        _edge.SetStyle(Paint.Style.Stroke);
        SetEdge(Resource.Color.line, 1);
        AddView(content);
        SetClipChildren(false);
        Elevation = context.Dp(9);
        OutlineProvider = new Outliner(this);
    }

    /// <summary>The space around it, which its shadow needs.</summary>
    public int Room => _room;

    public void SetEdge(int color, double width)
    {
        _edge.Color = Context!.Paint(color);
        _edge.StrokeWidth = Context!.Dp(width);
        Invalidate();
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
        _run = Motion.Run(Motion.In, Motion.Settle, share =>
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
        base.DispatchDraw(canvas);
        canvas.Restore();
        canvas.DrawPath(_shape, _edge);
    }

    private sealed class Outliner(Morph panel) : ViewOutlineProvider
    {
        public override void GetOutline(View? view, Outline? outline)
        {
            panel.Bound();
            outline?.SetRoundRect((int)panel._bounds.Left, (int)panel._bounds.Top, (int)panel._bounds.Right, (int)panel._bounds.Bottom, panel.Radius);
        }
    }
}
