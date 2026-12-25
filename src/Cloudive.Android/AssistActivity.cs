using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace Cloudive;

/// <summary>
/// What Android opens for its digital assistant, such as when the power button is held. Having this is what puts Cloudive
/// in that list. It shows nothing itself: it does what the accessibility shortcut does, and goes away.
/// </summary>
/// <remarks>
/// The other way to be an assistant, a VoiceInteractionService, would also make Cloudive the phone's speech recognizer,
/// which it isn't, and it needs one itself.
/// </remarks>
[Activity(Name = "app.cloudive.android.AssistActivity", Label = "Cloudive", Exported = true, Theme = "@style/Cloudive.Unseen",
    // On its own, so that it doesn't bring the settings screen along.
    TaskAffinity = "", LaunchMode = LaunchMode.SingleInstance, ExcludeFromRecents = true)]
[IntentFilter([Intent.ActionAssist], Categories = [Intent.CategoryDefault])]
public sealed class AssistActivity : Activity
{
    /// <summary>Asks for Circle to search, whatever it usually opens with. The tile in Quick Settings does.</summary>
    internal const string Circle = "app.cloudive.android.CIRCLE";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // Circling something is about the screen, and that's behind the lock.
        if (Intent?.Action != Circle && LockActivity.Open(this)) Finish();
        // The panel would show over the lock screen, to whoever has the phone.
        else if (GetSystemService(KeyguardService) is KeyguardManager { IsKeyguardLocked: true } guard)
            guard.RequestDismissKeyguard(this, new Unlocking(this));
        else Summon();
    }

    /// <param name="unlocked">Whether the lock screen has only just gone.</param>
    private void Summon(bool unlocked = false)
    {
        if (CloudiveService.Current is { } service) service.Summon(circle: Intent?.Action == Circle, peek: !unlocked);
        // It can't do anything until it's turned on, which that screen explains.
        else StartActivity(new Intent(this, typeof(SettingsActivity)).AddFlags(ActivityFlags.NewTask));
        Finish();
    }

    private sealed class Unlocking(AssistActivity assist) : KeyguardManager.KeyguardDismissCallback
    {
        public override void OnDismissSucceeded() => assist.Summon(unlocked: true);
        public override void OnDismissCancelled() => assist.Finish();
        public override void OnDismissError() => assist.Finish();
    }
}
