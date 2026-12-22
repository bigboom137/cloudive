using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Cloudive.Native;

/// <summary>An encoded screenshot. Width and Height are what the model sees, and what its coordinates refer to.</summary>
public sealed record Shot(byte[] Data, string MediaType, int Width, int Height)
{
    public string Base64 => Convert.ToBase64String(Data);
    public string DataUrl => $"data:{MediaType};base64,{Base64}";
}

/// <summary>One monitor, and the mapping between its real pixels and the scaled screenshots models work from.</summary>
public sealed class ScreenView
{
    public Rectangle Bounds { get; }
    public int ShotWidth { get; }
    public int ShotHeight { get; }

    public ScreenView(Rectangle bounds, int maxEdge)
    {
        Bounds = bounds;
        var scale = Math.Min(1.0, (double)maxEdge / Math.Max(bounds.Width, bounds.Height));
        ShotWidth = (int)Math.Round(bounds.Width * scale);
        ShotHeight = (int)Math.Round(bounds.Height * scale);
    }

    /// <summary>The monitor the cursor is on.</summary>
    public static ScreenView AtCursor(int maxEdge)
    {
        var p = Win32.CursorPosition();
        return new ScreenView(System.Windows.Forms.Screen.FromPoint(new Point(p.X, p.Y)).Bounds, maxEdge);
    }

    /// <summary>Maps screenshot pixels to real pixels, aiming for the middle of the area each one covers.</summary>
    /// <exception cref="ArgumentException">The point is outside the screenshot.</exception>
    public Px ToScreen(Px p)
    {
        if (p.X < 0 || p.Y < 0 || p.X > ShotWidth || p.Y > ShotHeight)
            throw new ArgumentException($"({p.X}, {p.Y}) is outside the {ShotWidth}x{ShotHeight} screenshot.");
        return new Px(
            Bounds.Left + Math.Min(Bounds.Width - 1, (int)((p.X + 0.5) * Bounds.Width / ShotWidth)),
            Bounds.Top + Math.Min(Bounds.Height - 1, (int)((p.Y + 0.5) * Bounds.Height / ShotHeight)));
    }

    public Px FromScreen(Px p) => new(
        Math.Clamp((p.X - Bounds.Left) * ShotWidth / Bounds.Width, 0, ShotWidth - 1),
        Math.Clamp((p.Y - Bounds.Top) * ShotHeight / Bounds.Height, 0, ShotHeight - 1));

    public Shot Capture() => Encode(Bounds, ShotWidth, ShotHeight);

    /// <summary>Captures part of the screen at full detail. The corners are in screenshot pixels.</summary>
    public Shot CaptureRegion(Px a, Px b)
    {
        var (p, q) = (ToScreen(a), ToScreen(b));
        var region = Rectangle.FromLTRB(Math.Min(p.X, q.X), Math.Min(p.Y, q.Y), Math.Max(p.X, q.X) + 1, Math.Max(p.Y, q.Y) + 1);
        if (region.Width < 8 || region.Height < 8) throw new ArgumentException("The zoom region is too small.");
        var scale = Math.Min((double)ShotWidth / region.Width, (double)ShotHeight / region.Height);
        return Encode(region, Math.Max(1, (int)(region.Width * scale)), Math.Max(1, (int)(region.Height * scale)));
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
            throw new InvalidOperationException("Couldn't capture the screen. It may be locked, or a security prompt may be open.", e);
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
