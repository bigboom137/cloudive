using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Cloudive.UI;

/// <summary>
/// Turns the real mouse pointer blue while the agent has it. Windows keeps the change until told otherwise, even
/// after the app that made it is gone, so <see cref="Restore"/> also runs whenever Cloudive starts or exits.
/// </summary>
internal static class BlueCursor
{
    // The arrow, text, link and "busy in the background" pointers.
    private static readonly uint[] Kinds = [32512, 32513, 32649, 32650];
    private const uint SPI_SETCURSORS = 0x0057;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CreateIconFromResourceEx(byte[] data, int size, bool icon, uint version, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetSystemCursor(nint cursor, uint kind);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint action, uint parameter, nint value, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyCursor(nint cursor);

    private static bool _on;

    public static void Apply(double scale)
    {
        if (_on) return;
        _on = true;
        // People can make their pointer bigger in Windows' accessibility settings.
        var chosen = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Cursors", "CursorBaseSize", 32) as int? ?? 32;
        var size = (int)(Math.Clamp(chosen, 32, 256) * scale);
        foreach (var kind in Kinds)
        {
            // Windows takes ownership of each cursor it accepts, so every kind needs its own.
            var cursor = Create(size);
            if (cursor != 0 && !SetSystemCursor(cursor, kind)) DestroyCursor(cursor);
        }
    }

    /// <summary>Puts back the pointers from the person's own Windows settings.</summary>
    public static void Restore()
    {
        _on = false;
        SystemParametersInfoW(SPI_SETCURSORS, 0, 0, 0);
    }

    internal static nint Create(int size)
    {
        // A cursor resource is the position of its tip followed by the picture.
        var tip = (ushort)Math.Round(4.0 * size / 32);
        byte[] data = [.. BitConverter.GetBytes(tip), .. BitConverter.GetBytes(tip), .. Png(size)];
        return CreateIconFromResourceEx(data, data.Length, icon: false, 0x00030000, size, size, 0);
    }

    internal static byte[] Png(int size)
    {
        var arrow = Geometry.Parse("M4,4 L4,22.7 L8.6,18.5 L11.7,25.6 L15,24.1 L11.9,17.3 L18.1,17.3 Z");
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
            foreach (var (width, alpha) in new[] { (8.0, 26), (6.0, 40), (4.6, 60) })
                draw.DrawGeometry(null, Outline(Color.FromArgb((byte)alpha, 0x38, 0xBD, 0xF8), width), arrow);
            draw.DrawGeometry(null, Outline(Colors.White, 3), arrow);
            draw.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0x38, 0xBD, 0xF8), Color.FromRgb(0x02, 0x84, 0xC7), 90), null, arrow);
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static Pen Outline(Color color, double width) => new(new SolidColorBrush(color), width) { LineJoin = PenLineJoin.Round };
}
