using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Runtime;

namespace Cloudive;

/// <summary>
/// What a long press on Cloudive's icon offers. It shows nothing itself. Only the home screen can open it, on Cloudive's
/// behalf, so that no other app gets to turn the microphone on.
/// </summary>
[Activity(Name = "app.cloudive.android.ShortcutActivity", Label = "Cloudive", Exported = false, Theme = "@style/Cloudive.Unseen", TaskAffinity = "", LaunchMode = LaunchMode.SingleInstance, ExcludeFromRecents = true)]
public sealed class ShortcutActivity : Activity
{
    private const string Ask = "app.cloudive.android.ASK", Live = "app.cloudive.android.LIVE", Fresh = "app.cloudive.android.FRESH";

    /// <summary>Tells the home screen about them. They stay until they're replaced.</summary>
    internal static void Offer(Context context)
    {
        if (context.GetSystemService(ShortcutService) is not ShortcutManager manager) return;
        ShortcutInfo Shortcut(string action, string name, string longer, int icon, int rank) => new ShortcutInfo.Builder(context, action)
            .SetShortLabel(name)!.SetLongLabel(longer)!.SetIcon(Icon.CreateWithResource(context, icon))!.SetRank(rank)!
            .SetIntent(new Intent(context, typeof(ShortcutActivity)).SetAction(action).AddFlags(ActivityFlags.NewTask))!.Build()!;
        try
        {
            manager.SetDynamicShortcuts([
                Shortcut(Ask, "Ask", "Ask or tell Cloudive", Resource.Mipmap.shortcut_ask, 0),
                Shortcut(Live, "Live", "Talk out loud", Resource.Mipmap.shortcut_live, 1),
                Shortcut(Fresh, "New chat", "Start a new chat", Resource.Mipmap.shortcut_new, 2),
            ]);
        }
        // Such as before the phone is first unlocked. There's always a next time.
        catch (Exception e) when (e is Java.Lang.IllegalStateException or Java.Lang.IllegalArgumentException) { }
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // Until it's turned on and has an AI there's nothing to ask, and that screen says what's missing.
        if (CloudiveService.Current is not { Ready: true } service) StartActivity(new Intent(this, typeof(SettingsActivity)).AddFlags(ActivityFlags.NewTask));
        else if (Intent?.Action == Fresh) StartActivity(new Intent(this, typeof(ChatActivity)).AddFlags(ActivityFlags.NewTask).PutExtra(ChatActivity.Fresh, true));
        // During a task there's no starting a conversation, but it can be told something.
        else if (Intent?.Action == Live && !service.Working) service.GoLive(goesOn: false);
        else service.Attach(null, "");
        Finish();
    }
}

/// <summary>Only here to put the shortcuts on the icon as soon as Cloudive is first started.</summary>
[Application]
public sealed class CloudiveApplication(IntPtr handle, JniHandleOwnership ownership) : Application(handle, ownership)
{
    public override void OnCreate()
    {
        base.OnCreate();
        ShortcutActivity.Offer(this);
    }
}
