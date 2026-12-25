using Android.AccessibilityServices;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Cloudive.Agent;
using Cloudive.Native;
using Path = Android.Graphics.Path;
using Rectangle = System.Drawing.Rectangle;
using Stroke = Android.AccessibilityServices.GestureDescription.StrokeDescription;

namespace Cloudive.Phone;

/// <summary>Cloudive's own things on the screen, which have to get out of the way of screenshots and touches.</summary>
internal interface ICurtain
{
    /// <summary>Clears them off the screen, and returns once the phone has drawn it without them.</summary>
    Task LiftAsync();
    void Drop();
    /// <summary>Whether something of Cloudive's is meant to stay up while it looks, such as in a conversation.</summary>
    bool Stays { get; }
    /// <summary>Lets touches in this area go through to the app underneath until the result is disposed.</summary>
    Task<IWay> MakeWayAsync(Rectangle area);
}

internal interface IWay : IDisposable
{
    /// <summary>Whether that many touches, all there were since the last time this was asked, got caught on the way after all.</summary>
    Task<bool> CaughtAsync(int touches);
}

/// <summary>The phone as the agent sees it: takes screenshots, touches and types through Android's accessibility service.</summary>
internal sealed class PhoneDesktop(AccessibilityService service, ICurtain curtain, Func<int> maxEdge) : IDesktop
{
    // Android turns down screenshots that come sooner than this after the last one.
    private static readonly long ShotGap = OperatingSystem.IsAndroidVersionAtLeast(31) ? 350 : 1050;
    private (string App, long Until) _silent = ("", 0);
    private static readonly TimeSpan InspectLimit = TimeSpan.FromMilliseconds(2500), PeekLimit = TimeSpan.FromMilliseconds(350);

    private readonly ScreenReader _reader = new(service);
    private readonly PhoneSystem _system = new(service);
    private readonly SemaphoreSlim _camera = new(1, 1);
    private long _lastShot = -10_000, _changedAt, _touchedUntil;
    private Px _last;

    /// <summary>Raised with the real screen position just before the agent touches there.</summary>
    public event Action<Px>? ActingAt;
    /// <summary>The person touched the screen while the agent was touching it.</summary>
    public event Action? Interrupted;

    private PhoneKeyboard Keyboard => field ??= new PhoneKeyboard(service, _reader);

    public ScreenView View { get; private set; } = Whole(service, 1920);
    public Px Cursor => View.FromScreen(_last);

    /// <summary>Whether a touch just now was the agent's own.</summary>
    public bool Touching => SystemClock.UptimeMillis() < Interlocked.Read(ref _touchedUntil);

    private static ScreenView Whole(Context context, int maxEdge)
    {
        var bounds = context.GetSystemService(Context.WindowService).JavaCast<IWindowManager>()!.MaximumWindowMetrics.Bounds;
        return new ScreenView(new Rectangle(0, 0, bounds.Width(), bounds.Height()), maxEdge);
    }

    public void SelectScreen() => View = Whole(service, maxEdge());

    /// <summary>An app changed something on the screen.</summary>
    public void OnChange() => Interlocked.Exchange(ref _changedAt, SystemClock.UptimeMillis());

    public Task<Shot> CaptureAsync(CancellationToken ct) => CaptureSettledAsync(ct);

    public async Task<Shot> CaptureSettledAsync(CancellationToken ct)
    {
        var start = SystemClock.UptimeMillis();
        await Task.Delay(180, ct);
        // Videos and spinners never settle, so there is a limit.
        while (SystemClock.UptimeMillis() is var now && now - start < 1800 && now - Interlocked.Read(ref _changedAt) < 260) await Task.Delay(40, ct);

        using var screen = await BehindAsync(ct) ?? await GrabAsync(ct);
        // Turned on its side, or unfolded.
        if (screen.Width != View.Bounds.Width || screen.Height != View.Bounds.Height) View = new ScreenView(new Rectangle(0, 0, screen.Width, screen.Height), maxEdge());
        return Encode(screen, View.Bounds, View.ShotWidth, View.ShotHeight);
    }

    public async Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct)
    {
        var (region, width, height) = View.CloseUp(a, b);
        using var screen = await GrabAsync(ct);
        if (screen.Width != View.Bounds.Width || screen.Height != View.Bounds.Height) throw new ArgumentException("The screen has turned. Take a new screenshot first.");
        return Encode(screen, region, width, height);
    }

    private static Shot Encode(Bitmap screen, Rectangle region, int width, int height)
    {
        using var result = Bitmap.CreateBitmap(width, height, Bitmap.Config.Argb8888!)!;
        using var canvas = new Canvas(result);
        using var paint = new Paint(PaintFlags.FilterBitmap);
        canvas.DrawBitmap(screen, new Rect(region.Left, region.Top, region.Right, region.Bottom), new Rect(0, 0, width, height), paint);
        using var stream = new MemoryStream();
        result.Compress(Bitmap.CompressFormat.Jpeg!, 88, stream);
        return new Shot(stream.ToArray(), "image/jpeg", width, height);
    }

    /// <summary>The screen as it is now, to be drawn on. Waits for whatever was over it to have gone.</summary>
    public async Task<(Bitmap Screen, ScreenMap Map)> FreezeAsync(CancellationToken ct)
    {
        var start = SystemClock.UptimeMillis();
        await Task.Delay(60, ct);
        while (SystemClock.UptimeMillis() is var now && now - start < 900 && now - Interlocked.Read(ref _changedAt) < 160 || SystemClock.UptimeMillis() - start < 900 && _reader.KeyboardTop() is not null) await Task.Delay(30, ct);
        // Apps that don't respond can hang this.
        var bounds = View.Bounds;
        var mapping = Task.Run(() => _reader.Map(bounds), ct);
        var screen = await GrabAsync(ct);
        await Task.WhenAny(mapping, Task.Delay(1000, ct));
        return (screen, mapping.IsCompletedSuccessfully ? mapping.Result : ScreenMap.Empty);
    }

    /// <summary>The screen as it is this very moment, for something that's about to cover it. Null if that would keep the person waiting.</summary>
    /// <param name="lift">Whether something of Cloudive's is in the way.</param>
    public async Task<(Bitmap Screen, Task<ScreenMap> Map)?> PeekAsync(bool lift)
    {
        if (_lastShot + ShotGap > SystemClock.UptimeMillis() || !_camera.Wait(0)) return null;
        var taken = new Taken();
        var seen = false;
        try
        {
            var limit = Task.Delay(PeekLimit);
            var bounds = Whole(service, 1).Bounds;
            // What's covered can't be asked about any more, so this gets the same time.
            var mapping = Task.Run(() => _reader.Map(bounds));
            if (lift) await curtain.LiftAsync();
            try
            {
                _lastShot = SystemClock.UptimeMillis();
                service.TakeScreenshot(Display.DefaultDisplay, service.MainExecutor!, taken);
                if (await Task.WhenAny(taken.Task, limit) == limit) return null;
            }
            finally { if (lift) curtain.Drop(); }
            var screen = await taken.Task;
            seen = true;
            await Task.WhenAny(mapping, limit);
            return (screen, mapping);
        }
        catch (Exception e) when (e is TooSoonException or InvalidOperationException) { return null; }
        finally
        {
            _camera.Release();
            // It would have the panel in it by now.
            if (!seen) taken.Discard();
        }
    }

    /// <summary>Only the app in front, which can be had without anything of Cloudive's having to blink. Null if that isn't possible, or isn't the whole screen.</summary>
    private async Task<Bitmap?> BehindAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(34) || !curtain.Stays || _reader.WholeWindow(View.Bounds) is not { } window) return null;
        await _camera.WaitAsync(ct);
        try
        {
            if (_lastShot + ShotGap - SystemClock.UptimeMillis() is > 0 and var wait) await Task.Delay((int)wait, ct);
            _lastShot = SystemClock.UptimeMillis();
            var taken = new Taken();
            service.TakeScreenshotOfWindow(window, service.MainExecutor!, taken);
            Bitmap screen;
            try { screen = await taken.Task.WaitAsync(TimeSpan.FromSeconds(3), ct); }
            catch { taken.Discard(); throw; }
            if (screen.Width == View.Bounds.Width && screen.Height == View.Bounds.Height) return screen;
            screen.Dispose();
            return null;
        }
        // The usual way may still work, and says what's wrong if not.
        catch (Exception e) when (e is TimeoutException or TooSoonException or InvalidOperationException) { return null; }
        finally { _camera.Release(); }
    }

    private async Task<Bitmap> GrabAsync(CancellationToken ct)
    {
        await _camera.WaitAsync(ct);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                if (_lastShot + ShotGap - SystemClock.UptimeMillis() is > 0 and var wait) await Task.Delay((int)wait, ct);
                var taken = new Taken();
                await curtain.LiftAsync();
                try
                {
                    _lastShot = SystemClock.UptimeMillis();
                    service.TakeScreenshot(Display.DefaultDisplay, service.MainExecutor!, taken);
                    return await taken.Task.WaitAsync(TimeSpan.FromSeconds(4), ct);
                }
                catch (TooSoonException) when (attempt < 4) { }
                catch (System.OperationCanceledException) { taken.Discard(); throw; }
                catch (Exception e) when (e is TimeoutException or TooSoonException) { throw new InvalidOperationException("Couldn't take a screenshot. The phone may be locked.", e); }
                finally { curtain.Drop(); }
            }
        }
        finally { _camera.Release(); }
    }

    private sealed class TooSoonException : Exception;

    private sealed class Taken : Java.Lang.Object, AccessibilityService.ITakeScreenshotCallback
    {
        private readonly TaskCompletionSource<Bitmap> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<Bitmap> Task => _done.Task;
        /// <summary>Nobody waits for it any more. It may still come, and is large.</summary>
        public void Discard() => _ = _done.Task.ContinueWith(late => { if (late.IsCompletedSuccessfully) late.Result.Dispose(); else _ = late.Exception; });

        public void OnSuccess(AccessibilityService.ScreenshotResult screenshot)
        {
            try
            {
                using var buffer = screenshot.HardwareBuffer;
                using var shared = Bitmap.WrapHardwareBuffer(buffer, screenshot.ColorSpace)!;
                _done.TrySetResult(shared.Copy(Bitmap.Config.Argb8888!, false)!);
                buffer.Close();
            }
            catch (Exception e) { _done.TrySetException(new InvalidOperationException("Couldn't read the screenshot.", e)); }
        }

        // 3 is ERROR_TAKE_SCREENSHOT_INTERVAL_TIME_SHORT.
        public void OnFailure(int errorCode) => _done.TrySetException(errorCode == 3
            ? new TooSoonException()
            : new InvalidOperationException($"Couldn't take a screenshot (error {errorCode}). The app in front may not allow it."));
    }

    public async Task<ActionTarget> InspectAsync(ComputerAction action)
    {
        Px? at = action.Kind switch
        {
            ActionKind.Click => action.At is { } p ? View.ToScreen(p) : null,
            ActionKind.Drag => action.From is { } p ? View.ToScreen(p) : null,
            _ => null,
        };
        // Apps that don't respond can hang these calls. A slow answer counts as no answer.
        var lookup = Task.Run(async () =>
        {
            string? found = null;
            var app = _reader.FrontPackage;
            // An app that never answers isn't waited for each time.
            var most = _silent.App == app && SystemClock.UptimeMillis() < _silent.Until ? 1 : 7;
            for (var tries = 0; at is { } place && tries < most && (found = _reader.NameAt(place, slidersOnly: action.Kind == ActionKind.Drag)) is null; tries++) await Task.Delay(250);
            if (at is not null && found is null && most > 1) _silent = (app, SystemClock.UptimeMillis() + 60_000);
            var name = at is not null ? found ?? ""
                : action.Kind is ActionKind.Key && Keyboard.EnterSends() && IsEnter(action.Text) ? "Send" : "";
            return new ActionTarget(_reader.FrontApp(), name);
        });
        return await Task.WhenAny(lookup, Task.Delay(InspectLimit)) == lookup ? await lookup : new ActionTarget("", "");
    }

    private static bool IsEnter(string key)
    {
        try { return KeyNames.ParseChord(key).Contains((ushort)0x0D); }
        catch (ArgumentException) { return false; }
    }

    public Task<string> UseSystemAsync(ComputerAction action, CancellationToken ct) => _system.UseAsync(action, ct);

    public async Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct)
    {
        if (action.Kind == ActionKind.Wait)
        {
            await Task.Delay(TimeSpan.FromSeconds(action.Seconds), ct);
            return;
        }

        // Otherwise it could change its own settings, such as what it has to ask about.
        var leaves = action.Kind == ActionKind.OpenApp || (action.Kind == ActionKind.Key && PhoneKeyboard.IsPhoneButton(action.Text));
        if (!leaves && _reader.FrontPackage == service.PackageName) throw new ArgumentException("This is Cloudive itself, which only the user may operate. Open another app, or ask them.");

        Px? at = action.At is { } a ? View.ToScreen(a) : null;
        switch (action.Kind)
        {
            case ActionKind.Click when action.Button == Native.MouseButton.Middle:
                throw new ArgumentException("A phone has no middle button.");

            case ActionKind.Click:
                var target = at ?? throw new ArgumentException("Missing coordinate.");
                if (action.Button == Native.MouseButton.Right) await TouchAsync([Line(target, target, 0, 750)], ct);
                else await TouchAsync(Enumerable.Range(0, Math.Clamp(action.Clicks, 1, 3)).Select(i => Line(target, target, i * 130, 55)).ToArray(), ct);
                break;

            case ActionKind.Drag:
                await TouchAsync([Line(View.ToScreen(action.From!.Value), at!.Value, 0, speed switch { Speed.Deliberate => 700, Speed.Balanced => 400, _ => 250 })], ct);
                break;

            case ActionKind.Scroll:
                await ScrollAsync(at, action.Direction, action.Amount, ct);
                break;

            case ActionKind.Type:
                await Keyboard.TypeAsync(action.Text, ct);
                break;

            case ActionKind.Key:
                await Keyboard.PressAsync(action.Text, action.Amount, ct);
                break;

            case ActionKind.OpenApp:
                var package = OpenApp(action.Text);
                // Its first screen takes longer to appear than anything else does, and is blank until then.
                for (var i = 0; i < 40 && !_reader.Showing(package); i++) await Task.Delay(100, ct);
                break;

            default:
                throw new ArgumentException("A phone can't do that. There is only touch.");
        }
        await Task.Delay(speed switch { Speed.Deliberate => 400, Speed.Balanced => 80, _ => 20 }, ct);
    }

    private readonly record struct Touch(Px From, Px To, int Start, int Length);

    private static Touch Line(Px from, Px to, int start, int length) => new(from, to, start, length);

    private async Task ScrollAsync(Px? over, string direction, int amount, CancellationToken ct)
    {
        var screen = View.Bounds;
        var sideways = direction is "left" or "right";
        // A swipe over the on-screen keyboard would type something.
        var height = Math.Min(screen.Height, _reader.KeyboardTop() ?? screen.Height);
        // Turned sideways, some apps have it cover everything. There'd be no end to scrolling in no space at all.
        if (height < screen.Height / 5) throw new ArgumentException("The on-screen keyboard is in the way. Press back to close it, then scroll.");
        var length = sideways ? screen.Width : height;
        // Touches that start at the very edge belong to the phone: back, home and notifications.
        var (low, high) = ((int)(length * 0.14), (int)(length * 0.86));
        var middle = over ?? new Px(screen.Width / 2, height / 2);
        middle = middle with { Y = Math.Min(middle.Y, (int)(height * 0.9)) };
        var left = (sideways ? screen.Width : screen.Height) * amount / 10;
        while (left > 8)
        {
            var distance = Math.Min(left, (int)(length * 0.55));
            left -= distance;
            // To see what's further down, the finger moves up.
            var forward = direction is "down" or "right";
            var from = sideways ? middle.X : middle.Y;
            from = forward ? Math.Clamp(from, low + distance, high) : Math.Clamp(from, low, high - distance);
            var to = forward ? from - distance : from + distance;
            await TouchAsync([sideways ? Line(new Px(from, middle.Y), new Px(to, middle.Y), 0, 320) : Line(new Px(middle.X, from), new Px(middle.X, to), 0, 320)], ct, hold: true);
        }
    }

    /// <param name="hold">Whether to stop for a moment before letting go, so that a list doesn't keep flying on.</param>
    private async Task TouchAsync(IReadOnlyList<Touch> touches, CancellationToken ct, bool hold = false)
    {
        ct.ThrowIfCancellationRequested();
        var all = touches.SelectMany(t => new[] { t.From, t.To }).ToList();
        var (left, top) = (all.Min(p => p.X), all.Min(p => p.Y));
        using var way = await curtain.MakeWayAsync(Rectangle.FromLTRB(left, top, all.Max(p => p.X) + 1, all.Max(p => p.Y) + 1));
        // The person may have opened the panel in the meantime, and this would land on it.
        ct.ThrowIfCancellationRequested();
        ActingAt?.Invoke(touches[0].From);

        for (var tries = 0; ; tries++)
        {
            var strokes = touches.Select(t => new Stroke(PathOf(t.From, t.To), t.Start, t.Length, hold)).ToArray();
            await SendAsync(strokes);
            // Not cancelled in between, because that would leave a finger down.
            if (hold) await SendAsync([strokes[0].ContinueStroke(PathOf(touches[0].To, touches[0].To), 0, 110, false)!]);
            if (tries == 2 || !await way.CaughtAsync(touches.Count)) break;
            // The app never got any of it, so it's no different from the first time.
            ct.ThrowIfCancellationRequested();
        }
        _last = touches[^1].To;
    }

    private static Path PathOf(Px from, Px to)
    {
        var path = new Path();
        path.MoveTo(from.X, from.Y);
        if (from != to) path.LineTo(to.X, to.Y);
        return path;
    }

    private async Task SendAsync(Stroke[] strokes)
    {
        using var builder = new GestureDescription.Builder();
        foreach (var stroke in strokes) builder.AddStroke(stroke);
        var length = strokes.Max(s => s.StartTime + s.Duration);
        Interlocked.Exchange(ref _touchedUntil, SystemClock.UptimeMillis() + length + 1500);
        var done = new Finished();
        try
        {
            if (!service.DispatchGesture(builder.Build()!, done, null)) throw new InvalidOperationException("Android didn't let Cloudive touch the screen. Turn it off and on again in Accessibility settings.");
            if (await done.Task.WaitAsync(TimeSpan.FromMilliseconds(length + 4000))) return;
        }
        catch (TimeoutException e) { throw new InvalidOperationException("The phone stopped responding to touches.", e); }
        finally { Interlocked.Exchange(ref _touchedUntil, SystemClock.UptimeMillis() + 250); }

        // Android drops the agent's touch as soon as a real finger comes down.
        Interrupted?.Invoke();
        throw new System.OperationCanceledException();
    }

    private sealed class Finished : AccessibilityService.GestureResultCallback
    {
        private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<bool> Task => _done.Task;
        public override void OnCompleted(GestureDescription? gestureDescription) => _done.TrySetResult(true);
        public override void OnCancelled(GestureDescription? gestureDescription) => _done.TrySetResult(false);
    }

    private string OpenApp(string name)
    {
        var manager = service.PackageManager!;
        var apps = manager.QueryIntentActivities(new Intent(Intent.ActionMain).AddCategory(Intent.CategoryLauncher), (Android.Content.PM.PackageInfoFlags)0)
            .Where(app => app.ActivityInfo?.PackageName is { } package && package != service.PackageName)
            .Select(app => (Name: (app.LoadLabel(manager) ?? "").Trim(), app.ActivityInfo!.PackageName, Activity: app.ActivityInfo.Name)).ToList();
        name = name.Trim();
        var close = apps.Where(app => app.Name.Contains(name, StringComparison.CurrentCultureIgnoreCase) || (app.Name.Length > 2 && name.Contains(app.Name, StringComparison.CurrentCultureIgnoreCase))).ToList();
        var exact = apps.Where(app => app.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if ((exact.Count > 0 ? exact : close) is not [var found, ..] || (exact.Count == 0 && close.Count > 1))
            throw new ArgumentException(close.Count > 0
                ? $"Several apps are called something like that: {string.Join(", ", close.Select(app => app.Name))}. Use the exact name."
                : $"There's no app called \"{name}\" on this phone. Try another name, or look in the app list.");
        try
        {
            service.StartActivity(new Intent(Intent.ActionMain).AddCategory(Intent.CategoryLauncher)
                .SetComponent(new ComponentName(found.PackageName!, found.Activity!)).AddFlags(ActivityFlags.NewTask | ActivityFlags.ResetTaskIfNeeded));
        }
        // It's just been updated or taken off the phone, or doesn't let itself be opened like this.
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException) { throw new ArgumentException($"Android couldn't open {found.Name}. Try its icon in the app list."); }
        return found.PackageName!;
    }

    // Every touch ends by itself.
    public void ReleaseAll() { }
}
