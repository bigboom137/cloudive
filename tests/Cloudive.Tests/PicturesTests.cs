using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cloudive.UI;

namespace Cloudive.Tests;

public sealed class PicturesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cloudive-pictures").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Red at the left, blue at the right.</summary>
    internal static BitmapSource Photo(int width, int height, byte alpha = 255)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var across = i % width / (double)width;
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = ((byte)(across * 255), 90, (byte)(255 - across * 255), alpha);
        }
        var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        picture.Freeze();
        return picture;
    }

    private static (byte Blue, byte Green, byte Red) Pixel(BitmapSource picture, int x, int y)
    {
        var pixel = new byte[4];
        new FormatConvertedBitmap(picture, PixelFormats.Bgr32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return (pixel[0], pixel[1], pixel[2]);
    }

    private string Write(string name, BitmapEncoder encoder, BitmapSource picture, ushort? orientation = null)
    {
        BitmapMetadata? notes = null;
        if (orientation is { } way)
        {
            notes = new BitmapMetadata("jpg");
            notes.SetQuery("System.Photo.Orientation", way);
        }
        encoder.Frames.Add(BitmapFrame.Create(picture, null, notes, null));
        var path = Path.Combine(_folder, name);
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    private static void OnStaThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { test(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(4000, 1000, 1568, 1568, 392)]
    [InlineData(300, 200, 1568, 300, 200)]
    [InlineData(5000, 1, 1000, 1000, 1)]
    public void Is_no_larger_than_the_AI_can_take(int width, int height, int most, int expectedWidth, int expectedHeight)
    {
        var small = Pictures.Shrink(Photo(width, height), most);
        Assert.Equal((expectedWidth, expectedHeight), (small.PixelWidth, small.PixelHeight));
        Assert.True(small.IsFrozen);
        var shot = Pictures.Encode(small, most);
        Assert.Equal((expectedWidth, expectedHeight, "image/jpeg"), (shot.Width, shot.Height, shot.MediaType));
        // The AI may have been changed since for one that takes less.
        Assert.InRange(Pictures.Encode(small, 200).Width, 1, 200);
    }

    [Fact]
    public void What_is_see_through_ends_up_white()
    {
        Assert.Equal(((byte)255, (byte)255, (byte)255), Pixel(Pictures.Shrink(Photo(20, 20, alpha: 0), 100), 10, 10));
        Assert.True(Pixel(Pictures.Shrink(Photo(20, 20), 100), 0, 10).Red > 240);
    }

    [Fact]
    public void Opens_a_picture_file_the_right_way_up() => OnStaThread(() =>
    {
        // Held on its side: what's stored on the left belongs at the top.
        var file = Write("Photo.JPG", new JpegBitmapEncoder(), Photo(400, 200), orientation: 6);
        var data = new DataObject(DataFormats.FileDrop, new[] { Path.Combine(_folder, "notes.txt"), file });
        Assert.True(Pictures.IsIn(data));
        var picture = Pictures.Take(data, 1000)!();
        Assert.Equal((200, 400), (picture.PixelWidth, picture.PixelHeight));
        Assert.True(Pixel(picture, 100, 10).Red > 200);
        Assert.True(Pixel(picture, 100, 390).Blue > 200);
    });

    [Fact]
    public void Takes_what_other_apps_copy() => OnStaThread(() =>
    {
        // Some leave how see-through it is empty, though none of it is meant to be.
        var copied = new DataObject(DataFormats.Bitmap, Photo(40, 20, alpha: 0));
        Assert.True(Pictures.IsIn(copied));
        Assert.True(Pixel(Pictures.Take(copied, 100)!(), 0, 5).Red > 200);

        var png = new MemoryStream(File.ReadAllBytes(Write("p.png", new PngBitmapEncoder(), Photo(40, 20))));
        Assert.Equal(40, Pictures.Take(new DataObject("PNG", png), 100)!().PixelWidth);

        Assert.False(Pictures.IsIn(new DataObject(DataFormats.UnicodeText, "words")));
        Assert.False(Pictures.IsIn(new DataObject(DataFormats.FileDrop, new[] { "report.docx" })));
        // It only says it's a picture.
        File.WriteAllText(Path.Combine(_folder, "fake.png"), "words");
        Assert.ThrowsAny<Exception>(Pictures.Take(new DataObject(DataFormats.FileDrop, new[] { Path.Combine(_folder, "fake.png") }), 100)!);
    });
}
