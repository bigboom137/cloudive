using Android.Content;
using Android.OS;
using Android.Runtime;
using Android.Views.Accessibility;
using Action = System.Action;
using Rectangle = System.Drawing.Rectangle;

namespace Cloudive.Phone;

/// <summary>What the island can say is going on. The order is the same as in Material Island's CloudiveTask.</summary>
internal enum IslandPhase { Nothing, Thinking, Acting, Paused, YourTurn, Listening, Done }

/// <summary>
/// The connection with Material Island, an app that draws an island around the camera. While it has room, it shows what's
/// going on instead of the pill, which would be in the same place. It gets the pill's words and gives back which button was
/// tapped. Questions are always asked here.
/// </summary>
internal sealed class IslandLink(Context context) : IDisposable
{
    private const string Package = "app.materialisland";
    // To the island. The numbers are the same in its CloudiveLink.kt.
    private const int Hello = 1, State = 2, Lift = 3, Touching = 4;
    // From the island.
    private const int CanShow = 1, Ready = 2, WasTouched = 3, Stop = 4, CarryOn = 5, Ask = 6, Listen = 7, WasCaught = 8;
    /// <summary>How long to wait for it to get out of the way. It normally takes a frame or two.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(1200);

    private readonly Dictionary<int, TaskCompletionSource<bool>> _waiting = [];
    private Connection? _connection;
    private Messenger? _island;
    private Watcher? _watcher;
    private (IslandPhase, string, bool) _shown;
    private int _uid = -1, _asked, _caught;

    /// <summary>Whether it shows what it's told to, or would. It doesn't in full screen, for example.</summary>
    public bool HasRoom { get; private set; }
    /// <summary>How many of the agent's touches it has caught, because Android was slow to let them through.</summary>
    public int Caught => Volatile.Read(ref _caught);
    public event Action? RoomChanged, Touched, StopClicked, ResumeClicked, AskClicked, ListenClicked;

    /// <summary>Connects as soon as Material Island is there, now or later.</summary>
    public void Open()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && _watcher is null)
            Accessibility.AddAccessibilityServicesStateChangeListener(context.MainExecutor!, _watcher = new Watcher(this));
        Connect();
    }

    private AccessibilityManager Accessibility => context.GetSystemService(Context.AccessibilityService).JavaCast<AccessibilityManager>()!;

    /// <summary>Connects if it's turned on and there's no connection yet, and lets go if it's been turned off.</summary>
    public void Connect()
    {
        // Whoever turned it on in Accessibility settings trusts it with more than it gets here. It also means it's running.
        var there = Accessibility.GetEnabledAccessibilityServiceList(Android.AccessibilityServices.FeedbackFlags.AllMask)?
            .Any(service => service.ResolveInfo?.ServiceInfo?.PackageName == Package) == true;
        if (there == _connection is not null) return;
        if (!there)
        {
            Disconnect();
            return;
        }
        var connection = new Connection(this);
        // Without AutoCreate, Android would wait for the island to start this by itself.
        bool bound;
        try { bound = context.BindService(new Intent().SetClassName(Package, Package + ".service.CloudiveLink"), connection, Bind.AutoCreate); }
        // It doesn't let other apps in. This runs while Cloudive is being turned on, which mustn't fail because of it.
        catch (Java.Lang.SecurityException) { bound = false; }
        // An older version of it doesn't have this. Android wants to be told either way.
        if (bound) _connection = connection;
        else context.UnbindService(connection);
    }

    private void Disconnect()
    {
        Lost();
        if (_connection is { } connection) context.UnbindService(connection);
        _connection = null;
    }

    private void Found(IBinder binder)
    {
        try { _uid = context.PackageManager!.GetPackageUid(Package, 0); }
        catch (Android.Content.PM.PackageManager.NameNotFoundException) { return; }
        _island = new Messenger(binder);
        var hello = Message.Obtain(null, Hello)!;
        hello.ReplyTo = new Messenger(new Inbox(this));
        Send(hello);
        var (phase, text, speaking) = _shown;
        _shown = default;
        Show(phase, text, speaking);
    }

    private void Lost()
    {
        _island = null;
        lock (_waiting)
        {
            foreach (var waiting in _waiting.Values) waiting.TrySetResult(false);
            _waiting.Clear();
        }
        SetRoom(false);
    }

    private void SetRoom(bool on)
    {
        if (HasRoom == on) return;
        HasRoom = on;
        RoomChanged?.Invoke();
    }

    public void Dispose()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && _watcher is not null) Accessibility.RemoveAccessibilityServicesStateChangeListener(_watcher);
        _watcher = null;
        Disconnect();
    }

    private bool Send(Message message)
    {
        if (_island is not { } island) return false;
        try
        {
            island.Send(message);
            return true;
        }
        catch (RemoteException) { return false; }
    }

    public void Show(IslandPhase phase, string text = "", bool speaking = false)
    {
        if (_shown == (phase, text, speaking)) return;
        _shown = (phase, text, speaking);
        var message = Message.Obtain(null, State, (int)phase, 0)!;
        message.Data!.PutString("text", text);
        message.Data.PutBoolean("speaking", speaking);
        Send(message);
    }

    // ----- getting out of the way. These are called from other threads.

    /// <summary>Clears it off the screen until it's called again with false.</summary>
    public Task LiftAsync(bool on) => AskAsync(id => Message.Obtain(null, Lift, on ? 1 : 0, id)!, on);

    /// <summary>Lets the agent's touches in this area through, until it's called again without one.</summary>
    /// <returns>Whether it was in the way.</returns>
    public Task<bool> MakeWayAsync(Rectangle? area) => AskAsync(id =>
    {
        var message = Message.Obtain(null, Touching, area is null ? 0 : 1, id)!;
        if (area is not { } a) return message;
        message.Data!.PutInt("left", a.Left);
        message.Data.PutInt("top", a.Top);
        message.Data.PutInt("right", a.Right);
        message.Data.PutInt("bottom", a.Bottom);
        return message;
    }, area is not null);

    private async Task<bool> AskAsync(Func<int, Message> message, bool answers)
    {
        if (_island is null) return false;
        var id = Interlocked.Increment(ref _asked);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (answers) lock (_waiting) _waiting[id] = ready;
        if (Send(message(id)) && answers) await Task.WhenAny(ready.Task, Task.Delay(Patience));
        lock (_waiting) _waiting.Remove(id);
        return ready.Task is { IsCompletedSuccessfully: true, Result: true };
    }

    private void Receive(Message message)
    {
        // Only the island was given a way to send these.
        if (message.SendingUid != _uid || _island is null) return;
        switch (message.What)
        {
            case CanShow: SetRoom(message.Arg1 == 1); break;
            case Ready: lock (_waiting) if (_waiting.TryGetValue(message.Arg1, out var waiting)) waiting.TrySetResult(message.Arg2 == 1); break;
            case WasTouched: Touched?.Invoke(); break;
            case WasCaught: Interlocked.Increment(ref _caught); break;
            case Stop: StopClicked?.Invoke(); break;
            case CarryOn: ResumeClicked?.Invoke(); break;
            case Ask: AskClicked?.Invoke(); break;
            case Listen: ListenClicked?.Invoke(); break;
        }
    }

    private sealed class Inbox(IslandLink link) : Handler(Looper.MainLooper!)
    {
        public override void HandleMessage(Message msg) => link.Receive(msg);
    }

    private sealed class Watcher(IslandLink link) : Java.Lang.Object, AccessibilityManager.IAccessibilityServicesStateChangeListener
    {
        public void OnAccessibilityServicesStateChanged(AccessibilityManager manager) => link.Connect();
    }

    private sealed class Connection(IslandLink link) : Java.Lang.Object, IServiceConnection
    {
        private bool Current => link._connection == this;

        public void OnServiceConnected(ComponentName? name, IBinder? service)
        {
            if (Current && service is not null) link.Found(service);
        }

        /// <summary>It crashed, or Android stopped it. Android connects this again once it's back.</summary>
        public void OnServiceDisconnected(ComponentName? name)
        {
            if (Current) link.Lost();
        }

        /// <summary>It was updated, and this connection won't come back.</summary>
        public void OnBindingDied(ComponentName? name)
        {
            if (!Current) return;
            link.Disconnect();
            link.Connect();
        }

        public void OnNullBinding(ComponentName? name) { }
    }
}
