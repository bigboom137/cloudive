using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Cloudive.UI;

namespace Cloudive.Tests;

/// <summary>How words are cut up to be shown, and what they and everything else look like.</summary>
public class CaptionTests
{
    [Fact]
    public void Long_answers_are_shown_a_piece_at_a_time()
    {
        Assert.Empty(CaptionWindow.Pages(" \n "));
        Assert.Equal(["Done. I sent it to Priya."], CaptionWindow.Pages("**Done.**\nI sent it  to `Priya`."));
        Assert.Equal(["Open cloudive v0.3.0 for $4.50"], CaptionWindow.Pages("Open cloudive v0.3.0 for $4.50"));
        Assert.Equal(["See TAP for more."], CaptionWindow.Pages("See [TAP](https://flytap.com/a) for more."));

        var sentences = Enumerable.Range(1, 12).Select(i => $"This is sentence number {i} of quite a few.").ToList();
        var pages = CaptionWindow.Pages(string.Join(" ", sentences));
        Assert.Equal(string.Join(" ", sentences), string.Join(" ", pages));
        Assert.All(pages, page => Assert.InRange(page.Length, 1, CaptionWindow.PageLength));
        Assert.All(pages, page => Assert.EndsWith("few.", page));
    }

    [Fact]
    public void Never_loses_or_halves_a_letter()
    {
        foreach (var text in new[] { string.Concat(Enumerable.Repeat("word ", 200)).Trim(), "a" + string.Concat(Enumerable.Repeat("😀", 300)), new string('x', 1000), string.Concat(Enumerable.Repeat("我找到了三个航班，最便宜的是早上那一班。", 20)) })
        {
            var pages = CaptionWindow.Pages(text);
            Assert.Equal(text.Replace(" ", ""), string.Concat(pages).Replace(" ", ""));
            Assert.All(pages, page => Assert.InRange(page.Length, 1, CaptionWindow.PageLength));
            Assert.All(pages, page => Assert.False(char.IsHighSurrogate(page[^1]) || char.IsLowSurrogate(page[0])));
        }
    }

    [Fact]
    public void Longer_pieces_stay_longer()
    {
        Assert.True(CaptionWindow.TimeToRead("Hi.", last: false) < CaptionWindow.TimeToRead("Hi there, how are you?", last: false));
        Assert.True(CaptionWindow.TimeToRead("Hi.", last: false) < CaptionWindow.TimeToRead("Hi.", last: true));
        Assert.True(CaptionWindow.TimeToRead("我找到了三个航班", last: false) > CaptionWindow.TimeToRead("abcdefgh", last: false));
    }

    // ----- shortcuts

    [Theory]
    [InlineData("Ctrl+Space", 2u, 0x20u)]
    [InlineData("ctrl + shift + space", 6u, 0x20u)]
    [InlineData("Super+J", 8u, 0x4Au)]
    [InlineData("Win+Shift+J", 12u, 0x4Au)]
    [InlineData("Alt+F12", 1u, 0x7Bu)]
    [InlineData("Ctrl+Alt+/", 3u, 0xBFu)]
    public void Reads_a_shortcut(string text, uint modifiers, uint key)
    {
        Assert.True(HotKey.TryParse(text, out var held, out var pressed));
        Assert.Equal((modifiers, key), (held, pressed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Shift")]
    // These would no longer type anything.
    [InlineData("A")]
    [InlineData("Shift+A")]
    [InlineData("F5")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Banana")]
    public void Turns_down_what_isnt_one(string text) => Assert.False(HotKey.TryParse(text, out _, out _));

    // ----- colors

    [Fact]
    public void Style_sheets_only_use_colors_there_are()
    {
        foreach (var name in new[] { "bar.css", "windows.css" })
        {
            var sheet = Regex.Replace(Skin.Sheet(name, 1), @"/\*.*?\*/", "", RegexOptions.Singleline);
            var known = Regex.Matches(Palette.Day.Definitions + sheet, @"@define-color (\w+)").Select(m => m.Groups[1].Value).ToHashSet();
            var used = Regex.Matches(sheet, @"@(?!define-color|keyframes|media|import)(\w+)").Select(m => m.Groups[1].Value).ToHashSet();
            Assert.NotEmpty(used);
            Assert.Empty(used.Except(known));
            Assert.Equal(sheet.Count(c => c == '{'), sheet.Count(c => c == '}'));
        }
        Assert.Equal(Regex.Replace(Palette.Day.Definitions, "#.*", ""), Regex.Replace(Palette.Dark.Definitions, "#.*", ""));
        Assert.All(Palette.Dark.Definitions.Trim().Split('\n'), line => Assert.Matches("^@define-color [a-z_]+ #[0-9A-F]{6};$", line));
    }

    [Theory]
    [InlineData("Day")]
    [InlineData("Night")]
    public void Colors_are_the_same_as_on_windows(string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var theirs = XDocument.Load(Path.Combine(Path.GetDirectoryName(Here())!, "../../src/Cloudive/UI", $"{name}.xaml")).Root!.Elements().Where(e => e.Name.LocalName is "SolidColorBrush" or "LinearGradientBrush")
            .ToDictionary(e => e.Attribute(x + "Key")!.Value, e => e.DescendantsAndSelf().Attributes("Color").Select(color => Convert.ToUInt32(color.Value[^6..], 16)).ToArray());
        var ours = name == "Night" ? Palette.Dark : Palette.Day;
        foreach (var part in typeof(Palette).GetProperties().Where(part => part.PropertyType == typeof(uint) || part.PropertyType == typeof(uint[])))
        {
            var colors = part.GetValue(ours) as uint[] ?? [(uint)part.GetValue(ours)!];
            Assert.Equal($"{part.Name} {string.Join(' ', theirs[part.Name].Select(color => $"{color:X6}"))}", $"{part.Name} {string.Join(' ', colors.Select(color => $"{color:X6}"))}");
        }

        static string Here([CallerFilePath] string here = "") => here;
    }

    [Theory]
    [InlineData("en-US")]
    // Written with a comma there, which a style sheet can't have.
    [InlineData("de-DE")]
    public void Style_sheets_grow_with_the_bar(string language)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(language);
        try
        {
            static List<double> Sizes(string sheet) => Regex.Matches(sheet, @"(?<![\w.,])(\d+(?:\.\d+)?)px").Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
            var (usual, large) = (Sizes(Skin.Sheet("bar.css", 1)), Skin.Sheet("bar.css", 1.25));
            Assert.NotEmpty(usual);
            Assert.DoesNotMatch(@"\d,\d+px", large);
            Assert.Equal(usual.Select(size => size * 1.25), Sizes(large), (a, b) => Math.Abs(a - b) < 0.01);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    /// <summary>How far apart two colors are for the eye, from 1 to 21, by the usual rule for whether words can be read.</summary>
    private static double Contrast(uint a, uint b)
    {
        static double Light(uint color)
        {
            double Part(int shift) => (color >> shift & 255) / 255.0 is var value && value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            return 0.2126 * Part(16) + 0.7152 * Part(8) + 0.0722 * Part(0);
        }
        var (one, other) = (Light(a), Light(b));
        return (Math.Max(one, other) + 0.05) / (Math.Min(one, other) + 0.05);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Words_can_be_read_in_every_color(bool night)
    {
        var colors = night ? Palette.Dark : Palette.Day;
        Assert.Equal(night, colors.Night);
        foreach (var (words, behind) in new[]
        {
            (colors.Text, colors.Surface), (colors.Text, colors.Haze), (colors.Text, colors.SurfaceHover), (colors.TextQuiet, colors.Surface), (colors.TextQuiet, colors.Haze), (colors.TextQuiet, colors.SurfaceHover),
            (colors.OnSky, colors.Sky), (colors.OnCoral, colors.Coral), (colors.Sky, colors.Surface), (colors.Coral, colors.Surface),
        }) Assert.True(Contrast(words, behind) >= 4.5, $"#{words:X6} on #{behind:X6} is only {Contrast(words, behind):0.00}.");
        Assert.True(Contrast(colors.FieldLine, colors.Surface) >= 3);
    }
}
