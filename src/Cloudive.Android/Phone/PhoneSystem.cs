using System.Globalization;
using Android.App;
using Android.Content;
using Android.Hardware.Camera2;
using Android.Media;
using Android.OS;
using Android.Provider;
using Android.Views;
using Cloudive.Agent;
using Stream = Android.Media.Stream;
using SystemSettings = Android.Provider.Settings.System;

namespace Cloudive.Phone;

/// <summary>Does what <see cref="PhoneTools"/> offers, by asking Android or the clock app rather than by touching the screen.</summary>
/// <param name="locked">Whether it's for the lock screen, where there's no doing it on the screen instead.</param>
internal sealed class PhoneSystem(Context context, bool locked = false)
{
    private string Otherwise => locked ? "It takes unlocking the phone." : "Do it on the screen instead.";

    private AudioManager Audio => (AudioManager)context.GetSystemService(Context.AudioService)!;
    private NotificationManager Notifications => (NotificationManager)context.GetSystemService(Context.NotificationService)!;

    /// <summary>Whether the person lets Cloudive change the brightness and whether the screen turns.</summary>
    public static bool ChangesDisplay(Context context) => SystemSettings.CanWrite(context);
    /// <summary>Whether the person lets Cloudive silence the phone.</summary>
    public static bool ChangesQuiet(Context context) => ((NotificationManager)context.GetSystemService(Context.NotificationService)!).IsNotificationPolicyAccessGranted;

    /// <returns>What to tell the model.</returns>
    /// <exception cref="ArgumentException">It couldn't be done, and why.</exception>
    public async Task<string> UseAsync(ComputerAction action, CancellationToken ct)
    {
        string Given(string name) => action.Input[name];
        int Number(string name, int least, int most) => int.Parse(Given(name), CultureInfo.InvariantCulture) is var n && n >= least && n <= most
            ? n : throw new ArgumentException($"{name} has to be from {least} to {most}.");
        try
        {
            if (action.Tool == PhoneTools.Timer) return await TimerAsync(Number("seconds", 1, 86400), Given("label"), ct);
            if (action.Tool == PhoneTools.Alarm) return await AlarmAsync(Number("hour", 0, 23), Number("minute", 0, 59), PhoneTools.Days(Given("days")), Given("label"), ct);
            if (action.Tool == PhoneTools.Setting) return await ChangeAsync(Given("setting"), Given("value"), ct);
            if (action.Tool == PhoneTools.Music) return await MusicAsync(Given("action"), ct);
            if (action.Tool == PhoneTools.Page) return await OpenAsync(Given("page"), ct);
            if (action.Tool == PhoneTools.Status) return Status();
        }
        catch (ActivityNotFoundException) { throw new ArgumentException($"This phone has no app that can do that directly. {Otherwise}"); }
        catch (Java.Lang.Exception e) { throw new ArgumentException($"Android didn't allow that ({e.Message}). {Otherwise}"); }
        throw new ArgumentException("This phone can't do that.");
    }

    // ----- the clock app

    private string InBackground => locked ? "" : " It normally does that in the background, with nothing to see, so don't open it to check. Only if the screenshot shows it waiting for something is there more to do.";

    private async Task<string> TimerAsync(int seconds, string label, CancellationToken ct)
    {
        var timer = new Intent(AlarmClock.ActionSetTimer).PutExtra(AlarmClock.ExtraLength, seconds).PutExtra(AlarmClock.ExtraSkipUi, true);
        if (label.Length > 0) timer.PutExtra(AlarmClock.ExtraMessage, label);
        Start(timer);
        await Task.Delay(700, ct);
        return $"The clock app was given a timer for {PhoneTools.Length(seconds)}.{InBackground}";
    }

    private async Task<string> AlarmAsync(int hour, int minute, IReadOnlyList<int> days, string label, CancellationToken ct)
    {
        var alarm = new Intent(AlarmClock.ActionSetAlarm).PutExtra(AlarmClock.ExtraHour, hour).PutExtra(AlarmClock.ExtraMinutes, minute).PutExtra(AlarmClock.ExtraSkipUi, true);
        if (days.Count > 0) alarm.PutIntegerArrayListExtra(AlarmClock.ExtraDays, days.Select(day => Java.Lang.Integer.ValueOf(day)!).ToList());
        if (label.Length > 0) alarm.PutExtra(AlarmClock.ExtraMessage, label);
        Start(alarm);
        // A clock app that wasn't running takes a few seconds. If there's an earlier alarm, this one can't be seen.
        var seen = await BecomesAsync(() => Next is { } next && (next.Hour, next.Minute) == (hour, minute), ct, tries: 40);
        return $"The clock app was given an alarm for {hour:00}:{minute:00}.{InBackground}{(seen ? $" {NextAlarm()}" : "")}";
    }

    private DateTimeOffset? Next => ((AlarmManager)context.GetSystemService(Context.AlarmService)!).NextAlarmClock is { } next
        ? DateTimeOffset.FromUnixTimeMilliseconds(next.TriggerTime).ToLocalTime() : null;

    private string NextAlarm() => Next is { } next ? $"The next alarm on this phone is {Say(next)}." : "No alarm is set on this phone.";

    private static string Say(DateTimeOffset time) => time.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    private void Start(Intent intent) => context.StartActivity(intent.AddFlags(ActivityFlags.NewTask));

    // ----- settings

    private ArgumentException NotAllowed(string what) => new(
        $"The user hasn't let Cloudive change {what} directly. {Otherwise} In your last message, mention that they can allow it in Cloudive's settings, in the Tasks tab, under Phone controls.");

    private async Task<string> ChangeAsync(string setting, string value, CancellationToken ct)
    {
        switch (setting)
        {
            case "flashlight":
                var light = PhoneTools.IsOn(value);
                var cameras = (CameraManager)context.GetSystemService(Context.CameraService)!;
                var camera = cameras.GetCameraIdList().FirstOrDefault(id => cameras.GetCameraCharacteristics(id).Get(CameraCharacteristics.FlashInfoAvailable!) is Java.Lang.Boolean has && has.BooleanValue())
                    ?? throw new ArgumentException("This phone has no flashlight.");
                cameras.SetTorchMode(camera, light);
                return $"The flashlight is {(light ? "on" : "off")}.";

            case "media_volume": return Volume(Stream.Music, "Media", value);
            case "ring_volume": return Volume(Stream.Ring, "Ring", value);
            case "notification_volume": return Volume(Stream.Notification, "Notification", value);
            case "alarm_volume": return Volume(Stream.Alarm, "Alarm", value);
            case "call_volume": return Volume(Stream.VoiceCall, "Call", value);

            case "ringer":
                var mode = value.Trim().ToLowerInvariant() switch
                {
                    "ring" or "normal" => RingerMode.Normal,
                    "vibrate" => RingerMode.Vibrate,
                    "silent" => RingerMode.Silent,
                    _ => throw new ArgumentException("ringer has to be ring, vibrate or silent."),
                };
                if (mode == RingerMode.Silent && !ChangesQuiet(context)) throw NotAllowed("whether the phone is silent");
                Audio.RingerMode = mode;
                if (!await BecomesAsync(() => Audio.RingerMode == mode, ct)) throw new ArgumentException($"Android left the ringer on {Name(Audio.RingerMode)}. {Otherwise}");
                return $"The ringer is set to {Name(mode)}.";

            case "do_not_disturb":
                var quiet = PhoneTools.IsOn(value);
                if (!ChangesQuiet(context)) throw NotAllowed("Do Not Disturb");
                Notifications.SetInterruptionFilter(quiet ? InterruptionFilter.Priority : InterruptionFilter.All);
                // From Android 15 on, an app can only end what it began itself.
                if (!await BecomesAsync(() => Quiet == quiet, ct)) throw new ArgumentException($"Do Not Disturb is still {(quiet ? "off" : "on, because something other than Cloudive turned it on")}. {(locked ? Otherwise : "Use quick_settings on the screen instead.")}");
                return $"Do Not Disturb is {(quiet ? "on" : "off")}.";

            case "brightness":
                if (!ChangesDisplay(context)) throw NotAllowed("the brightness");
                var auto = value.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase);
                var level = auto ? 0 : PhoneTools.Brightness(value, StoredBrightness);
                SystemSettings.PutInt(context.ContentResolver, SystemSettings.ScreenBrightnessMode, auto ? 1 : 0);
                if (auto) return "The brightness adjusts itself now.";
                SystemSettings.PutInt(context.ContentResolver, SystemSettings.ScreenBrightness, level);
                return $"The brightness is {PhoneTools.BrightnessPercent(level)}%, and no longer adjusts itself.";

            case "auto_rotate":
                if (!ChangesDisplay(context)) throw NotAllowed("whether the screen turns");
                var turns = PhoneTools.IsOn(value);
                SystemSettings.PutInt(context.ContentResolver, SystemSettings.AccelerometerRotation, turns ? 1 : 0);
                return $"Auto-rotate is {(turns ? "on" : "off")}.";

            default: throw new ArgumentException("That isn't one of the settings.");
        }
    }

    private string Volume(Stream stream, string name, string value)
    {
        var (audio, most) = (Audio, Audio.GetStreamMaxVolume(stream));
        var step = PhoneTools.Step(value, audio.GetStreamVolume(stream), audio.GetStreamMinVolume(stream), most);
        audio.SetStreamVolume(stream, step, 0);
        var now = audio.GetStreamVolume(stream);
        // Such as while the phone is on vibrate, or when an app has fixed it.
        if (now != step) throw new ArgumentException($"{name} volume stayed at {PhoneTools.Percent(now, most)}%. The ringer is set to {Name(audio.RingerMode)}, and Do Not Disturb is {(Quiet ? "on" : "off")}.");
        return $"{name} volume is {PhoneTools.Percent(now, most)}%.";
    }

    private bool Quiet => Notifications.CurrentInterruptionFilter is not (InterruptionFilter.All or InterruptionFilter.Unknown);

    private int StoredBrightness => SystemSettings.GetInt(context.ContentResolver, SystemSettings.ScreenBrightness, 128);

    private static string Name(RingerMode mode) => mode switch { RingerMode.Silent => "silent", RingerMode.Vibrate => "vibrate", _ => "ring" };

    /// <summary>Waits for Android to have done something it doesn't do at once.</summary>
    private static async Task<bool> BecomesAsync(Func<bool> done, CancellationToken ct, int tries = 12)
    {
        for (; !done(); tries--)
        {
            if (tries == 0) return false;
            await Task.Delay(80, ct);
        }
        return true;
    }

    // ----- the rest

    private async Task<string> MusicAsync(string action, CancellationToken ct)
    {
        var key = action switch { "play" => Keycode.MediaPlay, "pause" => Keycode.MediaPause, "next" => Keycode.MediaNext, _ => Keycode.MediaPrevious };
        var audio = Audio;
        audio.DispatchMediaKeyEvent(new KeyEvent(KeyEventActions.Down, key));
        audio.DispatchMediaKeyEvent(new KeyEvent(KeyEventActions.Up, key));
        // An app that wasn't running has to start first.
        if (action != "pause") await BecomesAsync(() => audio.IsMusicActive, ct);
        else await BecomesAsync(() => !audio.IsMusicActive, ct);
        if (action != "pause" && !audio.IsMusicActive) throw new ArgumentException($"Nothing is playing. No app may have been ready to{(locked ? ", and opening one takes unlocking the phone" : ", so open one and start it there")}.");
        return audio.IsMusicActive ? action == "pause" ? "Asked it to pause, but something is still playing." : "Something is playing." : "Nothing is playing now.";
    }

    private async Task<string> OpenAsync(string page, CancellationToken ct)
    {
        Start(new Intent(page switch
        {
            "wifi" => Settings.ActionWifiSettings,
            "internet" => Settings.ActionWirelessSettings,
            "bluetooth" => Settings.ActionBluetoothSettings,
            "airplane_mode" => Settings.ActionAirplaneModeSettings,
            "mobile_data" => Settings.ActionDataRoamingSettings,
            "location" => Settings.ActionLocationSourceSettings,
            "battery" => Settings.ActionBatterySaverSettings,
            "display" => Settings.ActionDisplaySettings,
            "sound" => Settings.ActionSoundSettings,
            "notifications" => "android.settings.NOTIFICATION_SETTINGS",
            "apps" => Settings.ActionManageApplicationsSettings,
            "storage" => Settings.ActionInternalStorageSettings,
            "date" => Settings.ActionDateSettings,
            "language" => Settings.ActionLocaleSettings,
            "security" => Settings.ActionSecuritySettings,
            "nfc" => Settings.ActionNfcSettings,
            "alarms" => AlarmClock.ActionShowAlarms,
            "timers" => AlarmClock.ActionShowTimers,
            _ => Settings.ActionSettings,
        }));
        await Task.Delay(900, ct);
        return "Opened it.";
    }

    private string Status()
    {
        var audio = Audio;
        string Loud(Stream stream) => $"{PhoneTools.Percent(audio.GetStreamVolume(stream), audio.GetStreamMaxVolume(stream))}%";
        var battery = (BatteryManager)context.GetSystemService(Context.BatteryService)!;
        var auto = SystemSettings.GetInt(context.ContentResolver, SystemSettings.ScreenBrightnessMode, 0) == 1;
        return $"""
            Now: {Say(DateTimeOffset.Now)}
            Battery: {battery.GetIntProperty((int)BatteryProperty.Capacity)}%{(battery.IsCharging ? ", charging" : "")}
            Volume: media {Loud(Stream.Music)}, ring {Loud(Stream.Ring)}, notifications {Loud(Stream.Notification)}, alarms {Loud(Stream.Alarm)}, calls {Loud(Stream.VoiceCall)}
            Ringer: {Name(audio.RingerMode)}
            Do Not Disturb: {(Quiet ? "on" : "off")}
            Brightness: {(auto ? "adjusts itself" : $"{PhoneTools.BrightnessPercent(StoredBrightness)}%")}
            Playing something: {(audio.IsMusicActive ? "yes" : "no")}
            {NextAlarm()}
            """;
    }
}
