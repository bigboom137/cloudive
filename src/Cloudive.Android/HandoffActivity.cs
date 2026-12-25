using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Cloudive.Phone;
using Uri = Android.Net.Uri;

namespace Cloudive;

/// <summary>
/// Fetches a picture for the next message: from the camera, from the person's photos, or from an app that shares one with
/// Cloudive. It shows nothing itself. What's shared is only put in the panel, for the person to send or not.
/// </summary>
[Activity(Name = "app.cloudive.android.HandoffActivity", Label = "Ask Cloudive", Exported = true, Theme = "@style/Cloudive.Unseen",
    TaskAffinity = "", ExcludeFromRecents = true, ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode)]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeTypes = ["image/*", "text/plain"])]
public sealed class HandoffActivity : Activity
{
    internal const string Take = "app.cloudive.android.TAKE", Pick = "app.cloudive.android.PICK";
    private const int MostText = 20_000;
    private Uri? _camera;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // Android puts it back like this if it needed the memory for the camera.
        if (savedInstanceState?.GetString("camera") is { } waiting)
        {
            _camera = Uri.Parse(waiting);
            return;
        }
        // What's shared is still there to be read. For the rest, the app that was opened answers.
        if (savedInstanceState is not null && Intent?.Action != Intent.ActionSend) return;
        try
        {
            switch (Intent?.Action)
            {
                case Take:
                    _camera = Shelf.Clear(this);
                    StartActivityForResult(new Intent(MediaStore.ActionImageCapture).PutExtra(MediaStore.ExtraOutput, _camera)
                        .AddFlags(ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantReadUriPermission), 1);
                    return;
                case Pick:
                    var pick = OperatingSystem.IsAndroidVersionAtLeast(33) ? new Intent(MediaStore.ActionPickImages) : new Intent(Intent.ActionGetContent).AddCategory(Intent.CategoryOpenable);
                    StartActivityForResult(pick!.SetType("image/*"), 2);
                    return;
                case Intent.ActionSend:
#pragma warning disable CA1422 // The newer way was unreliable when it was new.
                    var shared = Intent.GetParcelableExtra(Intent.ExtraStream)?.JavaCast<Uri>();
#pragma warning restore CA1422
                    var text = Intent.GetStringExtra(Intent.ExtraText) ?? "";
                    // An app could otherwise have Cloudive open a file that only Cloudive can.
                    if (shared is not null && (shared.Scheme != ContentResolver.SchemeContent || shared.Authority?.StartsWith(PackageName!) == true)) shared = null;
                    Deliver(shared, text.Length > MostText ? text[..MostText] : text);
                    return;
            }
        }
        catch (ActivityNotFoundException) { Android.Widget.Toast.MakeText(this, "This phone has no app for that.", Android.Widget.ToastLength.Long)!.Show(); }
        Deliver(null, "");
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutString("camera", _camera?.ToString());
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        Deliver(resultCode != Result.Ok ? null : requestCode == 1 ? _camera : data?.Data, "");
    }

    private async void Deliver(Uri? from, string text)
    {
        var service = CloudiveService.Current;
        if (service is null)
        {
            // It explains how to turn it on.
            StartActivity(new Intent(this, typeof(SettingsActivity)).AddFlags(ActivityFlags.NewTask));
            Finish();
            return;
        }
        Android.Graphics.Bitmap? picture = null;
        if (from is not null)
        {
            try { picture = await Task.Run(() => Pictures.Read(this, from, service.LargestPicture)); }
            catch (Exception e) when (e is Java.IO.IOException or Java.Lang.Exception or IOException or UnauthorizedAccessException)
            {
                Android.Util.Log.Warn("Cloudive", $"Couldn't open a picture: {e}");
                Android.Widget.Toast.MakeText(this, "That picture couldn't be opened.", Android.Widget.ToastLength.Long)!.Show();
            }
        }
        // Another has taken this one's place, and reads it again.
        if (IsDestroyed) return;
        // The address may only be good for as long as this is here.
        Finish();
        service.Attach(picture, text);
    }
}
