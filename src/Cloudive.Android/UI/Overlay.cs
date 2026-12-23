using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Views.InputMethods;
using Cloudive.Native;
using Cloudive.Phone;
using Rectangle = System.Drawing.Rectangle;

namespace Cloudive.UI;

/// <summary>Puts Cloudive's two windows over other apps: the bar, which can be touched, and the sky, which can't.</summary>
internal sealed class Overlay : ICurtain
{
    private const double Gap = 8;

    private readonly Context _context;
    private readonly IWindowManager _windows;
    private readonly PhoneSettings _settings;
    private readonly Handler _main = new(Looper.MainLooper!);
    private readonly WindowManagerLayoutParams _barPlace, _skyPlace;
    private int _lifted;
    private bool _shown, _letsThrough;
    private Rectangle _covers, _covered;
    private long _coveredUntil;

    public BarView Bar { get; }
    public SkyView Sky { get; }
    /// <summary>The bar was held down, which is the quick way to start talking.</summary>
    public event Action? Held;
    /// <summary>Something other than the bar was touched, by the person or by the agent.</summary>
    public event Action? TouchedOutside;

    public Overlay(Context context, PhoneSettings settings)
    {
        (_context, _settings) = (context, settings);
        _windows = context.GetSystemService(Context.WindowService).JavaCast<IWindowManager>()!;
        Bar = new BarView(context);
        Sky = new SkyView(context);

        _skyPlace = NewPlace(ViewGroup.LayoutParams.MatchParent, WindowManagerFlags.NotFocusable | WindowManagerFlags.NotTouchable | WindowManagerFlags.LayoutInScreen | WindowManagerFlags.LayoutNoLimits, "Cloudive captions");
        _barPlace = NewPlace(ViewGroup.LayoutParams.WrapContent, WindowManagerFlags.NotFocusable | WindowManagerFlags.NotTouchModal | WindowManagerFlags.WatchOutsideTouch | WindowManagerFlags.LayoutInScreen | WindowManagerFlags.LayoutNoLimits, "Cloudive");
        Bar.Reshaped += Place;
        Bar.LayoutChange += (_, _) => Remember();
        Bar.Touch += (_, e) =>
        {
            e.Handled = false;
            if (e.Event?.Action == MotionEventActions.Outside) TouchedOutside?.Invoke();
        };
        Bar.Grip.SetOnTouchListener(new Dragger(this));
        _windows.AddView(Sky, _skyPlace);
        Place();
    }

    private static WindowManagerLayoutParams NewPlace(int size, WindowManagerFlags flags, string title)
    {
        var place = new WindowManagerLayoutParams(size, size, WindowManagerTypes.AccessibilityOverlay, flags | WindowManagerFlags.HardwareAccelerated, Format.Translucent)
        {
            Gravity = GravityFlags.Top | GravityFlags.Left,
            LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.Always,
            // Positions are then counted from the corner of the screen, not from below the status bar.
            FitInsetsTypes = 0,
            SoftInputMode = SoftInput.AdjustNothing | SoftInput.StateVisible,
            Title = title,
        };
        // While it slides somewhere, it catches touches along the way.
        if (OperatingSystem.IsAndroidVersionAtLeast(35)) place.SetCanPlayMoveAnimation(false);
        return place;
    }

    public bool Shown => _shown;

    public void Show()
    {
        if (_shown) return;
        _shown = true;
        _windows.AddView(Bar, _barPlace);
        Place();
    }

    public void Hide()
    {
        if (!_shown) return;
        _shown = false;
        Bar.SetTyping(false);
        _windows.RemoveView(Bar);
    }

    public void Remove()
    {
        Hide();
        _windows.RemoveView(Sky);
    }

    // ----- where the bar goes

    private (Rect Screen, Insets Kept) Area()
    {
        var metrics = _windows.CurrentWindowMetrics;
        return (metrics.Bounds, metrics.WindowInsets.GetInsetsIgnoringVisibility(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout()));
    }

    /// <summary>Works out the bar's place and size from what it's showing.</summary>
    public void Place()
    {
        var (screen, kept) = Area();
        var right = _settings.BarOnRight;
        _barPlace.Gravity = GravityFlags.Top | (right ? GravityFlags.Right : GravityFlags.Left);
        _barPlace.X = _context.Dp(Gap) + (right ? kept.Right : kept.Left);
        _barPlace.Width = Bar.Wide ? Math.Min(screen.Width() - kept.Left - kept.Right - _context.Dp(2 * Gap), _context.Dp(420)) : ViewGroup.LayoutParams.WrapContent;

        double top = kept.Top + _context.Dp(4), bottom = screen.Height() - kept.Bottom - _context.Dp(BarView.Circle + 4);
        // The on-screen keyboard and the card both need the space below.
        if (Bar.Wide) bottom = Math.Max(top, screen.Height() * 0.28);
        _barPlace.Y = (int)Math.Clamp(screen.Height() * _settings.BarHeight, top, Math.Max(top, bottom));

        var focus = Bar.Typing;
        Flag(WindowManagerFlags.NotFocusable, !focus);
        // Stops the phone from switching off partway through a task.
        Flag(WindowManagerFlags.KeepScreenOn, Bar.Busy);
        Update();
        if (focus) _main.Post(() =>
        {
            if (!Bar.Typing || Bar.Input.HasFocus && Bar.Input.HasWindowFocus) return;
            Bar.Input.RequestFocus();
            // The window has to have become focusable first.
            _main.PostDelayed(() => Keyboard?.ShowSoftInput(Bar.Input, ShowFlags.Implicit), 120);
        });
        else if (Bar.Input.HasFocus)
        {
            Keyboard?.HideSoftInputFromWindow(Bar.WindowToken, HideSoftInputFlags.None);
            Bar.Input.ClearFocus();
        }
    }

    private InputMethodManager? Keyboard => (InputMethodManager?)_context.GetSystemService(Context.InputMethodService);

    private void Flag(WindowManagerFlags flag, bool on)
    {
        if (on) _barPlace.Flags |= flag;
        else _barPlace.Flags &= ~flag;
    }

    private void Update()
    {
        if (_shown) _windows.UpdateViewLayout(Bar, _barPlace);
    }

    private void Remember()
    {
        var at = new int[2];
        Bar.GetLocationOnScreen(at);
        var covers = new Rectangle(at[0], at[1], Bar.Width, Bar.Height);
        if (covers == _covers) return;
        // A card that has just closed still catches touches until the phone has caught up.
        if (_covers.Width > covers.Width || _covers.Height > covers.Height) (_covered, _coveredUntil) = (_covers, SystemClock.UptimeMillis() + 700);
        _covers = covers;
    }

    // ----- getting out of the way. These are called from other threads.

    private Task OnMainAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _main.Post(() =>
        {
            try { action(); done.TrySetResult(); }
            catch (Exception e) { done.TrySetException(e); }
        });
        return done.Task;
    }

    /// <summary>Waits for a change to be drawn and to reach the screen, however busy the phone is.</summary>
    private async Task DrawnAsync()
    {
        for (var i = 0; i < 2; i++)
        {
            var frame = new Frame();
            await OnMainAsync(() => Choreographer.Instance!.PostFrameCallback(frame));
            // There are no frames while the screen is off.
            await Task.WhenAny(frame.Task, Task.Delay(250));
        }
        await Task.Delay(45);
    }

    private sealed class Frame : Java.Lang.Object, Choreographer.IFrameCallback
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Task => _done.Task;
        public void DoFrame(long frameTimeNanos) => _done.TrySetResult();
    }

    public async Task LiftAsync()
    {
        await OnMainAsync(() =>
        {
            _lifted++;
            (Bar.Alpha, Sky.Alpha) = (0, 0);
        });
        await DrawnAsync();
    }

    public void Drop() => _main.Post(() =>
    {
        if (--_lifted == 0) (Bar.Alpha, Sky.Alpha) = (1, 1);
    });

    public async Task<IDisposable> MakeWayAsync(Rectangle area)
    {
        var slack = _context.Dp(12);
        var inTheWay = false;
        await OnMainAsync(() =>
        {
            Remember();
            var covers = SystemClock.UptimeMillis() < _coveredUntil ? Rectangle.Union(_covers, _covered) : _covers;
            inTheWay = _shown && Rectangle.Inflate(covers, slack, slack).IntersectsWith(area);
            if (!inTheWay) return;
            _letsThrough = true;
            Flag(WindowManagerFlags.NotTouchable, true);
            Update();
        });
        if (inTheWay) await DrawnAsync();
        return new Way(this);
    }

    private sealed class Way(Overlay overlay) : IDisposable
    {
        public void Dispose() => overlay._main.Post(() =>
        {
            if (!overlay._letsThrough) return;
            overlay._letsThrough = false;
            overlay.Flag(WindowManagerFlags.NotTouchable, false);
            overlay.Update();
        });
    }

    /// <summary>Tells a tap, a long press and a drag on the bar's icon apart.</summary>
    private sealed class Dragger(Overlay overlay) : Java.Lang.Object, View.IOnTouchListener
    {
        private float _x, _y;
        private int _fromX, _fromY;
        private bool _dragging, _held;
        private Java.Lang.IRunnable? _hold;

        public bool OnTouch(View? view, MotionEvent? e)
        {
            if (view is null || e is null) return false;
            // The agent's own touch, on its way to the app underneath.
            if (overlay._letsThrough) return true;
            var place = overlay._barPlace;
            var right = (place.Gravity & GravityFlags.Right) == GravityFlags.Right;
            float dx = e.RawX - _x, dy = e.RawY - _y;
            switch (e.Action)
            {
                case MotionEventActions.Down:
                    (_x, _y, _fromX, _fromY, _dragging, _held) = (e.RawX, e.RawY, place.X, place.Y, false, false);
                    view.PostDelayed(_hold = new Java.Lang.Runnable(() =>
                    {
                        _held = true;
                        view.PerformHapticFeedback(FeedbackConstants.LongPress);
                        overlay.Held?.Invoke();
                    }), ViewConfiguration.LongPressTimeout);
                    return true;

                case MotionEventActions.Move when !_held:
                    if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < ViewConfiguration.Get(overlay._context)!.ScaledTouchSlop * 1.5) return true;
                    _dragging = true;
                    view.RemoveCallbacks(_hold);
                    (place.X, place.Y) = (_fromX + (int)(right ? -dx : dx), _fromY + (int)dy);
                    overlay.Update();
                    return true;

                case MotionEventActions.Up or MotionEventActions.Cancel:
                    view.RemoveCallbacks(_hold);
                    if (_dragging)
                    {
                        var (screen, _) = overlay.Area();
                        overlay._settings.BarOnRight = e.RawX > screen.Width() / 2f;
                        overlay._settings.BarHeight = Math.Clamp((double)place.Y / screen.Height(), 0, 1);
                        overlay._settings.Save();
                        overlay.Place();
                    }
                    else if (!_held && e.Action == MotionEventActions.Up) overlay.Bar.OnGripTapped();
                    return true;
            }
            return true;
        }
    }
}
