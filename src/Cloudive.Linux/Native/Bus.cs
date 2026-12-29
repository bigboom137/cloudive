using System.Runtime.InteropServices;
using GException = GLib.GException;
using Variant = GLib.Variant;

namespace Cloudive.Native;

/// <summary>Talks to other programs over D-Bus. Every call can take a moment, so none of them are for the main thread.</summary>
internal static class Bus
{
    private const int Patience = 1500;
    private const string Properties = "org.freedesktop.DBus.Properties";

    public static Gio.DBusConnection Session => Gio.Functions.BusGetSync(Gio.BusType.Session, null);
    public static Gio.DBusConnection System => Gio.Functions.BusGetSync(Gio.BusType.System, null);

    /// <returns>Its answer, or null if there's none.</returns>
    public static Variant? Call(this Gio.DBusConnection bus, string who, string path, string kind, string method, params Variant[] with)
    {
        try { return bus.CallSync(who, path, kind, method, with.Length == 0 ? null : Variant.NewTuple(with), null, Gio.DBusCallFlags.None, Patience, null); }
        // It's gone, too slow, or can't do that.
        catch (GException) { return null; }
    }

    public static Variant? Get(this Gio.DBusConnection bus, string who, string path, string kind, string property) =>
        bus.Call(who, path, Properties, "Get", Variant.NewString(kind), Variant.NewString(property))?.At(0).GetVariant();

    public static void Set(this Gio.DBusConnection bus, string who, string path, string kind, string property, Variant value) =>
        bus.Call(who, path, Properties, "Set", Variant.NewString(kind), Variant.NewString(property), Variant.NewVariant(value));

    /// <summary>Hears about something others announce. Has to be called on the main thread, and calls back on it.</summary>
    /// <param name="who">Null for anybody.</param>
    /// <param name="path">Null for anything of theirs.</param>
    /// <param name="first">What the first thing it says has to be, or null for all of them.</param>
    /// <param name="heard">Gets who said it, about what, and the rest.</param>
    public static void Listen(this Gio.DBusConnection bus, string? who, string kind, string name, string? path, string? first, Action<string, string, Variant> heard)
    {
        // Straight to GLib, because the library in between can't pass on the words that come with these.
        Announced callback = (_, sender, about, _, _, with, _) =>
            heard(Marshal.PtrToStringUTF8(sender) ?? "", Marshal.PtrToStringUTF8(about) ?? "", new Variant(GLib.Internal.VariantOwnedHandle.FromUnowned(with)));
        // For as long as Cloudive runs, or it would be gone by the time GLib calls it.
        Kept.Add(callback);
        g_dbus_connection_signal_subscribe(bus.Handle.DangerousGetHandle(), who, kind, name, path, first, 0, callback, 0, 0);
    }

    private delegate void Announced(nint bus, nint sender, nint path, nint kind, nint name, nint with, nint data);
    private static readonly List<Announced> Kept = [];

    [DllImport("libgio-2.0.so.0")]
    private static extern uint g_dbus_connection_signal_subscribe(nint bus, [MarshalAs(UnmanagedType.LPUTF8Str)] string? sender, [MarshalAs(UnmanagedType.LPUTF8Str)] string kind, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? path, [MarshalAs(UnmanagedType.LPUTF8Str)] string? first, int flags, Announced callback, nint data, nint free);

    public static Variant At(this Variant variant, int index) => variant.GetChildValue((nuint)index);

    public static string Text(this Variant variant) => variant.GetTypeString() is "s" or "o" or "g" ? variant.GetString(out _) : "";

    public static IEnumerable<Variant> All(this Variant variant)
    {
        for (var i = 0; i < (int)variant.NChildren(); i++) yield return variant.At(i);
    }
}
