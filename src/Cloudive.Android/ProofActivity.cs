using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Hardware.Biometrics;
using Android.OS;
using Android.Widget;
using Java.Lang;

namespace Cloudive;

/// <summary>
/// Has the person prove that it's them, before Cloudive stops asking first. Android itself asks for the fingerprint, or for the
/// PIN, pattern or password of the phone, and only says whether it was right. This shows nothing of its own.
/// </summary>
[Activity(Name = "app.cloudive.android.ProofActivity", Label = "Cloudive", Exported = false, Theme = "@style/Cloudive.Unseen", TaskAffinity = "", ExcludeFromRecents = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode)]
public sealed class ProofActivity : Activity
{
    /// <summary>Set when the shield in the panel or in Live asked for it, which then comes back.</summary>
    internal const string FromPanel = "from_panel";
    internal const string Later = "Wait until the task is done, or stop it first.";
    // Faces only count on phones that are as sure of those as of a fingerprint.
    private const int Ways = (int)(BiometricManagerAuthenticators.BiometricStrong | BiometricManagerAuthenticators.DeviceCredential);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // During a task, it could be the AI that pressed the button, with the person only happening to look at the phone.
        var refused = CloudiveService.Current is not { } service ? "Turn Cloudive on first."
            : service.Working ? Later
            : (GetSystemService(BiometricService) as BiometricManager)?.CanAuthenticate(Ways) == BiometricCode.Success ? null
            : "Set up a screen lock on your phone first, with a fingerprint if it has a reader.";
        if (savedInstanceState is not null || refused is not null)
        {
            if (refused is not null) Say(refused);
            End(back: true);
            return;
        }
        new BiometricPrompt.Builder(this).SetTitle("Turn on unrestricted mode?")!
            .SetDescription("Cloudive won't ask before it sends, buys or deletes something you told it to. This ends when your phone locks, and after an hour.")!
            .SetAllowedAuthenticators(Ways)!.Build()!
            .Authenticate(new CancellationSignal(), MainExecutor!, new Answer(this));
    }

    private void Say(string message) => Toast.MakeText(this, message, ToastLength.Long)!.Show();

    private bool _ended;

    /// <param name="back">Whether to go back to where it was asked for, rather than only to Live, which has no other way to go on.</param>
    private void End(bool back)
    {
        if (_ended) return;
        _ended = true;
        Finish();
        if (Intent?.GetBooleanExtra(FromPanel, false) == true) CloudiveService.Current?.AfterProof(back);
    }

    protected override void OnDestroy()
    {
        End(back: false);
        base.OnDestroy();
    }

    private sealed class Answer(ProofActivity activity) : BiometricPrompt.AuthenticationCallback
    {
        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult? result) 
        {
            CloudiveService.Current?.TurnUnrestrictedOn();
            activity.End(back: true);
        }

        public override void OnAuthenticationError(BiometricErrorCode errorCode, ICharSequence? errString)
        {
            // Whoever called it off knows that.
            if (errorCode is not (BiometricErrorCode.UserCanceled or BiometricErrorCode.Canceled) && errString?.ToString() is { Length: > 0 } why) activity.Say(why);
            // Android calls it off itself when the person goes elsewhere.
            activity.End(back: errorCode != BiometricErrorCode.Canceled);
        }
    }
}
