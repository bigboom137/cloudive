using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Cloudive.UI;

namespace Cloudive.Tests;

public class TintTests
{
    /// <summary>The colors the phone app really has, by name.</summary>
    private static Dictionary<string, int> Colors(string folder, [CallerFilePath] string here = "") =>
        XDocument.Load(Path.Combine(Path.GetDirectoryName(here)!, "../../src/Cloudive.Android/Resources", folder, "colors.xml")).Descendants("color")
            .ToDictionary(c => c.Attribute("name")!.Value, c => unchecked((int)(0xFF000000 | uint.Parse(c.Value.TrimStart('#'), NumberStyles.HexNumber))));

    [Theory]
    [InlineData("values")]
    [InlineData("values-night")]
    public void Words_can_be_read_in_every_color(string folder)
    {
        var colors = Colors(folder);
        foreach (var (words, behind) in new[] { ("text", "surface"), ("text", "haze"), ("text_quiet", "surface"), ("text_quiet", "haze"), ("on_sky", "sky"), ("sky", "surface") })
        {
            var usual = Tint.Contrast(colors[words], colors[behind]);
            // A wallpaper can lead to any of these.
            for (var turn = 0; turn < 360; turn += 5)
                foreach (var strength in new[] { 0, 0.2, 0.6, 1, 1.1 })
                {
                    var contrast = Tint.Contrast(Tint.Turn(colors[words], turn, strength), Tint.Turn(colors[behind], turn, strength));
                    Assert.True(contrast >= Math.Min(4.4, usual - 0.15), $"{words} on {behind}, {turn}° at {strength}: {contrast:0.00}, usually {usual:0.00}");
                }
        }
    }

    [Fact]
    public void The_usual_blue_stays_exactly_as_it_is() =>
        Assert.All(Colors("values").Values, color => Assert.Equal(color, Tint.Turn(color, 0)));

    [Fact]
    public void White_black_and_opacity_stay_too()
    {
        Assert.Equal(unchecked((int)0xFFFFFFFF), Tint.Turn(unchecked((int)0xFFFFFFFF), 120));
        Assert.Equal(unchecked((int)0xFF000000), Tint.Turn(unchecked((int)0xFF000000), 120));
        Assert.Equal(0x40, Tint.Turn(0x400A78C2, 120) >> 24);
    }

    [Fact]
    public void It_ends_up_in_the_color_that_was_asked_for()
    {
        var sky = Colors("values")["sky"];
        Assert.InRange(Tint.HueOf(sky), Tint.Sky - 4, Tint.Sky + 4);
        foreach (var hue in new[] { 55, 150, 195, 295, 350 }) Assert.InRange(Tint.HueOf(Tint.Turn(sky, hue - Tint.Sky)), hue - 5, hue + 5);
        Assert.InRange(Tint.StrengthOf(Tint.Turn(sky, 0, 0)), 0, 0.01);
    }
}
