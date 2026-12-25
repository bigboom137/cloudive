using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using Cloudive.Agent;
using Windows.Media.Control;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Cloudive.Native;

/// <summary>The parts of Windows behind <see cref="PcTools"/>: the Start menu, the volume, and whatever is playing.</summary>
/// <param name="screen">The monitor that's being worked on.</param>
internal sealed class WindowsPc(InputSender input, Func<Rectangle> screen) : IPc
{
    private const string Folder = "shell:AppsFolder";
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10), Arrives = TimeSpan.FromSeconds(6);

    private (IReadOnlyList<PcApp> Apps, DateTime At) _known = ([], default);

    // ----- apps and pages

    public async Task<IReadOnlyList<PcApp>> AppsAsync(bool fresh)
    {
        // Even then, twice in a few seconds won't turn up anything new.
        if (DateTime.UtcNow - _known.At > (fresh ? TimeSpan.FromSeconds(5) : Fresh)) _known = (await OnShellThreadAsync(ReadApps), DateTime.UtcNow);
        return _known.Apps;
    }

    /// <summary>The Start menu takes several times as long to read from any other kind of thread.</summary>
    private static Task<T> OnShellThreadAsync<T>(Func<T> read)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(read()); }
            catch (Exception e) { done.SetException(new ArgumentException($"The Start menu couldn't be read. ({e.Message})", e)); }
        }) { IsBackground = true, Name = "Start menu" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Everything the Start menu has, apps from the Store included.</summary>
    private static List<PcApp> ReadApps()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        var apps = new List<PcApp>();
        foreach (var item in shell.NameSpace(Folder).Items())
        {
            string name = item.Name, id = item.Path;
            // Only apps from the Store have this in it, and nothing needs to be known about those.
            var packaged = id.Contains('!');
            var target = packaged ? "" : item.ExtendedProperty("System.Link.TargetParsingPath") as string ?? "";
            var program = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            // The last are Windows' own, such as File Explorer.
            apps.Add(new PcApp(name, id, program ? Path.GetFileNameWithoutExtension(target) : "",
                packaged || program || PcTools.IsGame(id) || PcTools.IsGame(target) || target.StartsWith("::{", StringComparison.Ordinal)));
        }
        return apps;
    }

    // By what Windows knows it by, and not by the name the model gave. This is what clicking it in the Start menu does.
    public Task<Arrival> OpenAsync(PcApp app, CancellationToken ct) => app.IsApp ? StartAsync($"{Folder}\\{app.Id}", app.Program, ct) : throw new ArgumentException("That isn't an app.");

    public Task<Arrival> OpenAsync(Uri link, CancellationToken ct) => link.Scheme is "http" or "https" ? StartAsync(link.AbsoluteUri, "", ct) : throw new ArgumentException("That isn't a web page.");

    private async Task<Arrival> StartAsync(string what, string program, CancellationToken ct)
    {
        var before = Win32.GetForegroundWindow();
        var title = Win32.Title(before);
        ct.ThrowIfCancellationRequested();
        input.Nudge();
        try
        {
            // It doesn't return until the person has answered, if the app needs their permission.
            await Task.Run(() => Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })?.Dispose(), ct).WaitAsync(ct);
        }
        // 1223 is ERROR_CANCELLED.
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new ArgumentException(e.NativeErrorCode == 1223 ? "The user said no when Windows asked for permission." : $"Windows couldn't open that. ({e.Message})");
        }

        for (var clock = Stopwatch.StartNew(); clock.Elapsed < Arrives; await Task.Delay(100, ct))
        {
            var front = Win32.GetForegroundWindow();
            if (front == 0 || Win32.IsOwnWindow(front)) continue;
            // It may have been in front all along, or be a browser that only got another tab.
            // A new title only says so if there's no telling which program it is. A music app's changes with every song.
            if (front == before && !(program.Length > 0 ? Win32.ProcessName(front).Equals(program, StringComparison.OrdinalIgnoreCase) : Win32.Title(front) != title)) continue;
            // It may still be on its way to where it was last time.
            await Task.Delay(300, ct);
            return System.Windows.Forms.Screen.FromHandle(Win32.GetForegroundWindow()).Bounds.IntersectsWith(screen()) ? Arrival.Here : Arrival.OtherMonitor;
        }
        return Arrival.NotYet;
    }

    // ----- sound

    public (int Percent, bool Muted)? Volume
    {
        get
        {
            if (Speakers() is not { } speakers) return null;
            speakers.GetMasterVolumeLevelScalar(out var level);
            speakers.GetMute(out var muted);
            return ((int)Math.Round(level * 100), muted);
        }
        set
        {
            if (value is not { } wanted || Volume is not { } now || Speakers() is not { } speakers) return;
            var nobody = Guid.Empty;
            if (wanted.Percent != now.Percent) speakers.SetMasterVolumeLevelScalar(wanted.Percent / 100f, ref nobody);
            if (wanted.Muted != now.Muted) speakers.SetMute(wanted.Muted, ref nobody);
        }
    }

    /// <summary>Where sound goes now. Asked for each time, because headphones come and go.</summary>
    private static IAudioEndpointVolume? Speakers()
    {
        try
        {
            var devices = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            devices.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device);
            var kind = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref kind, 23 /* CLSCTX_ALL */, 0, out var volume);
            return (IAudioEndpointVolume)volume;
        }
        catch (COMException) { return null; }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int states, out nint devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid kind, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    }

    // The ones that aren't used are here because the order is what counts.
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(nint notify);
        void UnregisterControlChangeNotify(nint notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float decibels, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float decibels);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float decibels, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float decibels);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    public async Task<IReadOnlyList<IPlayer>> PlayersAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var first = manager.GetCurrentSession()?.SourceAppUserModelId;
            return manager.GetSessions().OrderByDescending(session => session.SourceAppUserModelId == first).Select(session => new Player(session)).ToList();
        }
        // Some editions of Windows come without it.
        catch (Exception e) when (e is COMException or TypeLoadException) { return []; }
    }

    private sealed class Player(GlobalSystemMediaTransportControlsSession session) : IPlayer
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

        public string App { get; } = NameOf(session.SourceAppUserModelId);

        public bool Playing
        {
            get
            {
                try { return session.GetPlaybackInfo()?.PlaybackStatus == PlaybackStatus.Playing; }
                // It was closed in the meantime.
                catch (COMException) { return false; }
            }
        }

        public async Task<string> TitleAsync()
        {
            try
            {
                var about = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(Patience);
                return string.IsNullOrWhiteSpace(about?.Artist) ? about?.Title ?? "" : $"{about.Title}, by {about.Artist}";
            }
            catch (Exception e) when (e is COMException or TimeoutException) { return ""; }
        }

        public async Task<bool> DoAsync(string action)
        {
            try
            {
                return await (action switch
                {
                    "play" => session.TryPlayAsync(),
                    "pause" => session.TryPauseAsync(),
                    "next" => session.TrySkipNextAsync(),
                    _ => session.TrySkipPreviousAsync(),
                }).AsTask().WaitAsync(Patience);
            }
            catch (Exception e) when (e is COMException or TimeoutException) { return false; }
        }

        private static string NameOf(string id)
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                if (shell.NameSpace(Folder).ParseName(id)?.Name is string { Length: > 0 } name) return name;
            }
            catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            // Those that aren't in the Start menu by that go by the name of their program.
            return id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? id[..^4] : id.Length > 0 ? id : "An app";
        }
    }

    // ----- the rest

    public (int Percent, bool Charging)? Battery => System.Windows.Forms.SystemInformation.PowerStatus is var power
        && !power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) && power.BatteryLifePercent is >= 0 and <= 1
        ? ((int)Math.Round(power.BatteryLifePercent * 100), power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online) : null;
}
