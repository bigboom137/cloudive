using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Cloudive.Native;

public sealed partial class ScreenView
{
    /// <summary>What Windows calls the monitor.</summary>
    private string _monitor = "";

    /// <summary>The monitor the cursor is on.</summary>
    public static ScreenView AtCursor(int maxEdge)
    {
        var p = Win32.CursorPosition();
        return Of(System.Windows.Forms.Screen.FromPoint(new Point(p.X, p.Y)), maxEdge);
    }

    private static ScreenView Of(System.Windows.Forms.Screen screen, int maxEdge) => new(screen.Bounds, maxEdge) { _monitor = screen.DeviceName };

    /// <summary>The same monitor as it is now. It may have got another resolution or been turned, or been unplugged, and then it's the main one.</summary>
    public ScreenView Current(int maxEdge)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var now = screens.FirstOrDefault(screen => screen.DeviceName == _monitor) ?? System.Windows.Forms.Screen.PrimaryScreen;
        return now is null || now.Bounds == Bounds ? this : Of(now, maxEdge);
    }

    public Shot Capture() => Encode(Bounds, ShotWidth, ShotHeight);

    /// <summary>Captures part of the screen at full detail. The corners are in screenshot pixels.</summary>
    public Shot CaptureRegion(Px a, Px b)
    {
        var (region, width, height) = CloseUp(a, b);
        return Encode(region, width, height);
    }

    /// <summary>A tiny greyscale copy of the screen, for noticing when it has stopped changing.</summary>
    internal byte[] Thumbprint()
    {
        using var full = Grab(Bounds);
        using var small = Resize(full, 96, 54, InterpolationMode.Bilinear);
        var bytes = new byte[96 * 54];
        for (var y = 0; y < 54; y++)
            for (var x = 0; x < 96; x++)
                bytes[y * 96 + x] = (byte)(small.GetPixel(x, y).GetBrightness() * 255);
        return bytes;
    }

    private static Shot Encode(Rectangle region, int width, int height)
    {
        using var full = Grab(region);
        using var scaled = full.Width == width && full.Height == height ? null : Resize(full, width, height, InterpolationMode.HighQualityBicubic);
        using var stream = new MemoryStream();
        using var options = new EncoderParameters(1);
        options.Param[0] = new EncoderParameter(Encoder.Quality, 85L);
        (scaled ?? full).Save(stream, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), options);
        return new Shot(stream.ToArray(), "image/jpeg", width, height);
    }

    private static Bitmap Grab(Rectangle region)
    {
        var bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var g = Graphics.FromImage(bitmap);
            g.CopyFromScreen(region.Location, Point.Empty, region.Size);
            return bitmap;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            bitmap.Dispose();
            throw new InvalidOperationException("Couldn't see the screen. It may be locked, or a Windows permission prompt may be open. Deal with that, then say continue.", e);
        }
    }

    private static Bitmap Resize(Bitmap source, int width, int height, InterpolationMode mode)
    {
        var result = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = mode;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(source, 0, 0, width, height);
        return result;
    }
}
