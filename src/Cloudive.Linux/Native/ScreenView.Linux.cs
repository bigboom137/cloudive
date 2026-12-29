namespace Cloudive.Native;

public sealed partial class ScreenView
{
    /// <summary>What Hyprland calls the monitor.</summary>
    internal string Monitor { get; private init; } = "";

    /// <summary>One monitor. Its bounds are in the pixels that windows are laid out in, which are larger than real ones if it's scaled.</summary>
    internal static ScreenView Of(Monitor monitor, int maxEdge) => new(monitor.Bounds, maxEdge) { Monitor = monitor.Name };
}
