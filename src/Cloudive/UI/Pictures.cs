using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>Makes what the person pastes or drops into a picture to send to the AI.</summary>
internal static class Pictures
{
    // Windows needs an add-on from its store for the last few, and says so by failing to open them.
    private static readonly HashSet<string> Kinds = new([".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif"], StringComparer.OrdinalIgnoreCase);
    // Browsers and drawing apps offer this too. Unlike the usual kind, it's clear about what's see-through.
    private const string Png = "PNG";

    private static string? FileIn(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) ? (data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(file => Kinds.Contains(Path.GetExtension(file))) : null;

    public static bool IsIn(IDataObject data) => data.GetDataPresent(Png) || data.GetDataPresent(DataFormats.Bitmap) || FileIn(data) is not null;

    /// <summary>Takes a picture out of what was pasted or dropped. What it returns opens it, which can take a while and can be done on any thread.</summary>
    /// <param name="most">The longest side it may have.</param>
    public static Func<BitmapSource>? Take(IDataObject data, int most)
    {
        if (FileIn(data) is { } file)
            return () =>
            {
                using var stream = File.OpenRead(file);
                return Read(stream, most);
            };
        if (data.GetDataPresent(Png) && data.GetData(Png) is MemoryStream png) return () => Read(png, most);
        if (data.GetData(DataFormats.Bitmap) is not BitmapSource copied) return null;
        copied.Freeze();
        // Many apps leave how see-through it is empty, which would make all of it invisible.
        return () => Shrink(new FormatConvertedBitmap(copied, PixelFormats.Bgr32, null, 0), most);
    }

    internal static BitmapSource Read(Stream stream, int most)
    {
        var picture = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        // Phones save photos the way the sensor was held, and note which way is up.
        var turn = Orientation(picture) switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        return Shrink(turn == 0 ? picture : new TransformedBitmap(picture, new RotateTransform(turn)), most);
    }

    private static int Orientation(BitmapFrame picture)
    {
        try { return (picture.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") as ushort? ?? 1; }
        // Not every kind of picture can say.
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or IOException) { return 1; }
    }

    /// <summary>A copy that's no larger than it has to be, on white where it's see-through.</summary>
    internal static BitmapSource Shrink(BitmapSource picture, int most)
    {
        var share = Math.Min(1.0, most / (double)Math.Max(picture.PixelWidth, picture.PixelHeight));
        // A thin line mustn't shrink to nothing.
        var scale = new ScaleTransform(Math.Max(share, 1.0 / picture.PixelWidth), Math.Max(share, 1.0 / picture.PixelHeight));
        var small = new FormatConvertedBitmap(share < 1 ? new TransformedBitmap(picture, scale) : picture, PixelFormats.Pbgra32, null, 0);
        var (width, height) = (small.PixelWidth, small.PixelHeight);
        var pixels = new byte[width * height * 4];
        small.CopyPixels(pixels, width * 4, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var white = (byte)(255 - pixels[i + 3]);
            if (white == 0) continue;
            for (var color = i; color < i + 3; color++) pixels[color] = (byte)Math.Min(255, pixels[color] + white);
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        result.Freeze();
        return result;
    }

    public static Shot Encode(BitmapSource picture, int most)
    {
        // The AI may have been changed for one that takes smaller ones.
        if (Math.Max(picture.PixelWidth, picture.PixelHeight) > most) picture = Shrink(picture, most);
        var encoder = new JpegBitmapEncoder { QualityLevel = 88, Frames = { BitmapFrame.Create(picture) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return new Shot(stream.ToArray(), "image/jpeg", picture.PixelWidth, picture.PixelHeight);
    }
}
