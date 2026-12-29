using Cloudive.Native;
using Cloudive.UI;
using SkiaSharp;

namespace Cloudive.Tests;

public class PicturesTests
{
    private static byte[] Save(SKBitmap picture, SKEncodedImageFormat kind = SKEncodedImageFormat.Png)
    {
        using var data = picture.Encode(kind, 95);
        return data.ToArray();
    }

    private static byte[] Plain(int width, int height, SKColor color, SKEncodedImageFormat kind = SKEncodedImageFormat.Png)
    {
        using var picture = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        picture.Erase(color);
        return Save(picture, kind);
    }

    /// <summary>The colors of the corners, from the top left, clockwise.</summary>
    private static string Corners(Shot shot)
    {
        using var read = SKBitmap.Decode(shot.Data);
        Assert.Equal((shot.Width, shot.Height), (read.Width, read.Height));
        int x = read.Width / 5, y = read.Height / 5;
        return string.Concat(new[] { (x, y), (read.Width - x, y), (read.Width - x, read.Height - y), (x, read.Height - y) }.Select(at => read.GetPixel(at.Item1, at.Item2) switch
        {
            { Red: > 200, Green: > 200, Blue: > 200 } => 'w',
            { Red: > 200, Green: < 60 } => 'r',
            { Green: > 200, Red: < 60 } => 'g',
            { Blue: > 200, Red: < 60 } => 'b',
            _ => '?',
        }));
    }

    /// <summary>A photo with red, green, blue and white in its corners, clockwise from the top left when it's upright, saved the way a camera held like that does.</summary>
    /// <param name="orientation">By the numbers in the Exif standard, which say where the first row and the first column belong.</param>
    private static byte[] Photo(int orientation)
    {
        // Upright, this is 200 wide and 120 tall.
        static SKColor Upright(int x, int y) => (x < 100, y < 60) switch { (true, true) => SKColors.Red, (false, true) => new(0, 255, 0), (false, false) => SKColors.Blue, _ => SKColors.White };
        var sideways = orientation >= 5;
        using var stored = new SKBitmap(new SKImageInfo(sideways ? 120 : 200, sideways ? 200 : 120, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (var row = 0; row < stored.Height; row++)
            for (var column = 0; column < stored.Width; column++)
                stored.SetPixel(column, row, orientation switch
                {
                    1 => Upright(column, row), // The first row is the top, and the first column the left.
                    2 => Upright(199 - column, row), // top, right
                    3 => Upright(199 - column, 119 - row), // bottom, right
                    4 => Upright(column, 119 - row), // bottom, left
                    5 => Upright(row, column), // left, top
                    6 => Upright(199 - row, column), // right, top
                    7 => Upright(199 - row, 119 - column), // right, bottom
                    _ => Upright(row, 119 - column), // left, bottom
                });
        var file = Save(stored, SKEncodedImageFormat.Jpeg);
        // What a camera adds right at the start of a JPEG: one note, which is the orientation.
        byte[] note = [.. "Exif\0\0"u8, .. "MM\0\x2A\0\0\0\x08"u8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0];
        return [file[0], file[1], 0xFF, 0xE1, 0, (byte)(note.Length + 2), .. note, .. file[2..]];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Photos_are_upright_however_the_phone_was_held(int orientation)
    {
        var shot = Pictures.Read(Photo(orientation), 1000);
        Assert.Equal((200, 120), (shot.Width, shot.Height));
        Assert.Equal("rgbw", Corners(shot));
        // Making it smaller at the same time changes nothing about that.
        var small = Pictures.Read(Photo(orientation), 100);
        Assert.Equal((100, 60), (small.Width, small.Height));
        Assert.Equal("rgbw", Corners(small));
    }

    [Theory]
    [InlineData(4000, 1000, 1568, 1568, 392)]
    [InlineData(1000, 4000, 1568, 392, 1568)]
    [InlineData(300, 200, 1568, 300, 200)]
    [InlineData(1568, 10, 1568, 1568, 10)]
    // A thin line is still there.
    [InlineData(5000, 1, 1000, 1000, 1)]
    [InlineData(1, 5000, 1000, 1, 1000)]
    public void Is_no_larger_than_the_AI_can_take(int width, int height, int most, int expectedWidth, int expectedHeight)
    {
        var shot = Pictures.Read(Plain(width, height, SKColors.Red), most);
        Assert.Equal((expectedWidth, expectedHeight, "image/jpeg"), (shot.Width, shot.Height, shot.MediaType));
        using var read = SKBitmap.Decode(shot.Data);
        Assert.Equal((expectedWidth, expectedHeight), (read.Width, read.Height));
        Assert.True(read.GetPixel(expectedWidth / 2, expectedHeight / 2).Red > 240);
    }

    [Fact]
    public void What_is_see_through_ends_up_white()
    {
        Assert.Equal("wwww", Corners(Pictures.Read(Plain(20, 20, SKColors.Transparent), 100)));
        // Black that can be half seen through is grey, and not darker than that.
        using var read = SKBitmap.Decode(Pictures.Read(Plain(20, 20, new SKColor(0, 0, 0, 128)), 100).Data);
        Assert.InRange(read.GetPixel(10, 10).Red, 124, 130);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void Opens_the_usual_kinds(SKEncodedImageFormat kind)
    {
        Assert.Equal("rrrr", Corners(Pictures.Read(Plain(40, 30, SKColors.Red, kind), 100)));
    }

    [Fact]
    public void Says_so_when_it_isnt_a_picture()
    {
        foreach (var file in new byte[][] { [], "words"u8.ToArray(), [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A], new byte[5000] }) Assert.ThrowsAny<IOException>(() => Pictures.Read(file, 100));
        // A download that broke off. What there is of it can be shown, or it can be refused, but it can't bring anything down.
        try { Pictures.Read(Photo(1)[..400], 100); }
        catch (IOException) { }
    }

    [Fact]
    public void Shrinks_again_for_an_AI_that_takes_less()
    {
        var shot = Pictures.Read(Plain(400, 200, SKColors.Red), 1000);
        Assert.Same(shot, Pictures.Fit(shot, 400));
        var small = Pictures.Fit(shot, 100);
        Assert.Equal((100, 50), (small.Width, small.Height));
        Assert.Equal("rrrr", Corners(small));
    }
}
