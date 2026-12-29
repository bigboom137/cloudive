using System.Drawing;
using Cloudive.Native;
using SkiaSharp;

namespace Cloudive.Tests;

public class ScreenTests
{
    private const uint Xrgb = 1, Argb = 0;

    /// <summary>The number a kind of pixels goes by, from its four letters.</summary>
    private static uint Kind(string letters) => (uint)(letters[0] | letters[1] << 8 | letters[2] << 16 | letters[3] << 24);

    /// <summary>Puts one letter in each pixel, by its color.</summary>
    private static readonly Dictionary<char, SKColor> Paint = new()
    {
        ['r'] = SKColors.Red, ['g'] = new(0, 255, 0), ['b'] = SKColors.Blue, ['w'] = SKColors.White, ['k'] = SKColors.Black, ['y'] = new(255, 255, 0),
    };

    private static SKBitmap Draw(params string[] rows)
    {
        var picture = new SKBitmap(new SKImageInfo(rows[0].Length, rows.Length, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (var y = 0; y < rows.Length; y++)
            for (var x = 0; x < rows[y].Length; x++) picture.SetPixel(x, y, Paint[rows[y][x]]);
        return picture;
    }

    private static string[] Describe(SKBitmap picture) => Enumerable.Range(0, picture.Height)
        .Select(y => string.Concat(Enumerable.Range(0, picture.Width).Select(x => Paint.First(p => p.Value == picture.GetPixel(x, y).WithAlpha(255)).Key))).ToArray();

    // ----- reading

    [Theory]
    // In memory, from the first byte to the last: blue, green, red.
    [InlineData("XR24", "203040FF")]
    [InlineData("AR24", "203040FF")]
    [InlineData("XB24", "403020FF")]
    [InlineData("AB24", "403020FF")]
    public void Reads_the_usual_kinds_of_pixels(string letters, string bytes)
    {
        // These two are older than their letters, and have a number of their own.
        var format = letters switch { "XR24" => Xrgb, "AR24" => Argb, _ => Kind(letters) };
        using var picture = Screen.ToPicture(Convert.FromHexString(bytes), format, 1, 1, 4);
        Assert.Equal(new SKColor(0x40, 0x30, 0x20), picture.GetPixel(0, 0));
    }

    [Theory]
    [InlineData("XR30", 1023, 512, 0)]
    [InlineData("AR30", 1023, 512, 0)]
    [InlineData("XB30", 0, 512, 1023)]
    [InlineData("AB30", 0, 512, 1023)]
    public void Reads_pixels_with_10_bits_for_each_color(string letters, uint high, uint middle, uint low)
    {
        // Red is at the top in the first two, and at the bottom in the others. What's in the last two bits means nothing.
        foreach (var rest in new[] { 0u, 3u })
        {
            using var picture = Screen.ToPicture(BitConverter.GetBytes(rest << 30 | high << 20 | middle << 10 | low), Kind(letters), 1, 1, 4);
            var color = picture.GetPixel(0, 0);
            var (red, blue) = letters[1] == 'R' ? (high, low) : (low, high);
            Assert.Equal((red / 1023 * 255, blue / 1023 * 255), ((uint)color.Red, (uint)color.Blue));
            Assert.InRange(color.Green, 127, 128);
        }
    }

    [Fact]
    public void Rows_can_be_longer_than_the_picture()
    {
        // Two pixels a row, and then eight bytes that aren't part of it.
        var pixels = Convert.FromHexString("0000FF00" + "00FF0000" + "1122334455667788" + "FF000000" + "FFFFFF00" + "1122334455667788");
        using var picture = Screen.ToPicture(pixels, Xrgb, 2, 2, 16);
        Assert.Equal(["rg", "bw"], Describe(picture));
    }

    [Fact]
    public void What_is_in_the_byte_that_means_nothing_makes_no_difference()
    {
        // Most graphics drivers leave zero there, which would be see-through if it did mean something.
        var pixels = Enumerable.Range(0, 64 * 64).SelectMany(i => new byte[] { 0, 0, 255, (byte)(i % 2 == 0 ? 0 : 77) }).ToArray();
        foreach (var transform in new[] { 0, 2, 4 })
        {
            using var picture = Screen.Turn(Screen.ToPicture(pixels, Xrgb, 64, 64, 64 * 4), transform, upsideDown: false);
            Assert.All(Screen.Thumbprint(picture, []), value => Assert.InRange(value, 126, 128));
            foreach (var size in new[] { 64, 32 })
            {
                using var read = SKBitmap.Decode(Screen.Encode(picture, size, size).Data);
                var color = read.GetPixel(size / 2, size / 2);
                Assert.True(color.Red > 245 && color.Green < 10 && color.Blue < 10, color.ToString());
            }
        }
    }

    [Fact]
    public void Says_so_when_it_cant_read_a_kind()
    {
        Assert.Contains("HDR", Assert.Throws<InvalidOperationException>(() => Screen.ToPicture(new byte[8], Kind("XR4H"), 1, 1, 8)).Message);
    }

    // ----- turning

    /// <summary>
    /// What a monitor's panel gets, by the definition of wl_output.transform: "an initial flip around a vertical axis followed by
    /// rotation", which is counter-clockwise.
    /// </summary>
    private static string[] OnPanel(string[] rows, int transform)
    {
        if (transform >= 4) rows = rows.Select(row => string.Concat(row.Reverse())).ToArray();
        for (var turn = 0; turn < transform % 4; turn++)
        {
            // Counter-clockwise, the last column becomes the first row.
            var before = rows;
            rows = Enumerable.Range(0, before[0].Length).Select(row => string.Concat(before.Select(line => line[^(row + 1)]))).ToArray();
        }
        return rows;
    }

    private static readonly string[] Upright = ["rgb", "wky"];

    [Fact]
    public void The_definition_is_what_it_says()
    {
        Assert.Equal(["by", "gk", "rw"], OnPanel(Upright, 1));
        Assert.Equal(["ykw", "bgr"], OnPanel(Upright, 2));
        Assert.Equal(["bgr", "ykw"], OnPanel(Upright, 4));
        Assert.Equal(["rw", "gk", "by"], OnPanel(Upright, 5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Pictures_of_a_turned_monitor_are_upright(int transform)
    {
        var panel = OnPanel(Upright, transform);
        using var turned = Screen.Turn(Draw(panel), transform, upsideDown: false);
        Assert.Equal(Upright, Describe(turned));
        // Some graphics drivers hand over the last row first.
        using var other = Screen.Turn(Draw([.. panel.Reverse()]), transform, upsideDown: true);
        Assert.Equal(Upright, Describe(other));
    }

    [Fact]
    public void Large_pictures_turn_without_blurring()
    {
        // An odd number of pixels one way and an even number the other, so the middle is between two in one of them.
        var random = new Random(4);
        var upright = Enumerable.Range(0, 33).Select(_ => string.Concat(Enumerable.Range(0, 64).Select(_ => "rgbwky"[random.Next(6)]))).ToArray();
        for (var transform = 0; transform < 8; transform += 2)
        {
            using var turned = Screen.Turn(Draw(OnPanel(upright, transform)), transform, upsideDown: false);
            Assert.Equal(upright, Describe(turned));
        }
    }

    // ----- sending

    [Fact]
    public void Sends_a_picture_in_the_size_the_AI_was_told()
    {
        using var picture = new SKBitmap(new SKImageInfo(400, 200, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(picture))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(200, 0, 200, 200, new SKPaint { Color = SKColors.Blue });
        }
        foreach (var (width, height) in new[] { (400, 200), (100, 50), (800, 400) })
        {
            var shot = Screen.Encode(picture, width, height);
            Assert.Equal(("image/jpeg", width, height), (shot.MediaType, shot.Width, shot.Height));
            using var read = SKBitmap.Decode(shot.Data);
            Assert.Equal((width, height), (read.Width, read.Height));
            Assert.InRange(read.GetPixel(width / 4, height / 2).Red, 250, 255);
            var right = read.GetPixel(width * 3 / 4, height / 2);
            Assert.True(right.Red < 10 && right.Blue > 245, right.ToString());
        }
    }

    // ----- noticing changes

    private static SKBitmap Plain(SKColor color, int width = 960, int height = 540)
    {
        var picture = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        picture.Erase(color);
        return picture;
    }

    [Fact]
    public void A_thumbprint_tells_where_something_changed()
    {
        using var before = Plain(SKColors.White);
        using var after = Plain(SKColors.White);
        // Ten by ten of these are one of the small ones.
        using (var canvas = new SKCanvas(after)) canvas.DrawRect(200, 100, 100, 50, new SKPaint { Color = SKColors.Black });
        var (a, b) = (Screen.Thumbprint(before, []), Screen.Thumbprint(after, []));
        Assert.Equal(96 * 54, a.Length);
        Assert.All(a, value => Assert.Equal(255, value));
        for (var y = 0; y < 54; y++)
            for (var x = 0; x < 96; x++)
            {
                if (x is > 20 and < 29 && y is > 10 and < 14) Assert.InRange(b[y * 96 + x], 0, 5);
                if (x is < 19 or > 30 || y is < 9 or > 15) Assert.InRange(b[y * 96 + x], 250, 255);
            }
    }

    [Fact]
    public void A_thumbprint_leaves_out_what_it_should()
    {
        using var before = Plain(SKColors.White);
        using var after = Plain(SKColors.White);
        using (var canvas = new SKCanvas(after)) canvas.DrawRect(480, 270, 480, 270, new SKPaint { Color = SKColors.Red });
        RectangleF corner = new(0.49f, 0.48f, 0.51f, 0.52f);
        Assert.NotEqual(Screen.Thumbprint(before, []), Screen.Thumbprint(after, []));
        Assert.Equal(Screen.Thumbprint(before, [corner]), Screen.Thumbprint(after, [corner]));
        // Something partly off the screen.
        Assert.Equal(Screen.Thumbprint(before, [new(-1, -1, 3, 3)]), new byte[96 * 54]);
    }
}
