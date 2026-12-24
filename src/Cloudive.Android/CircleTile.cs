using Android.App;
using Android.Content;
using Android.Service.QuickSettings;

namespace Cloudive;

/// <summary>A tile in Quick Settings that starts Circle to search.</summary>
[Service(Name = "app.cloudive.android.CircleTile", Label = "Circle to search", Icon = "@drawable/ic_circle", Exported = true, Permission = Android.Manifest.Permission.BindQuickSettingsTile)]
[IntentFilter([ActionQsTile])]
public sealed class CircleTile : TileService
{
    public override void OnStartListening()
    {
        if (QsTile is not { } tile) return;
        tile.State = CloudiveService.Current is null ? TileState.Inactive : TileState.Active;
        tile.UpdateTile();
    }

    public override void OnClick()
    {
        // It asks to unlock by itself.
        var open = new Intent(this, typeof(AssistActivity)).SetAction(AssistActivity.Circle).AddFlags(ActivityFlags.NewTask);
        if (OperatingSystem.IsAndroidVersionAtLeast(34)) StartActivityAndCollapse(PendingIntent.GetActivity(this, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!);
        else
#pragma warning disable CA1422
            StartActivityAndCollapse(open);
#pragma warning restore CA1422
    }
}
