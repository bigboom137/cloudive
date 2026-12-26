using System.Collections.Concurrent;
using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;

namespace Cloudive.UI;

/// <summary>What the ball of light in Live does with a voice.</summary>
/// <param name="Strength">How strongly it reacts, as a percentage of the usual.</param>
/// <param name="Speed">How fast it turns, likewise.</param>
internal readonly record struct BallMoves(BallShape Shape, int Strength, int Speed)
{
    public static readonly BallMoves Usual = new(BallShape.Veils, 100, 100);

    /// <summary>How far to go for a voice that's this loud, from 0 to 1. A greater strength mostly lifts the quiet ones, because there's only so much space.</summary>
    public float For(float loud)
    {
        var strength = Strength / 100f;
        return Shape == BallShape.Still ? 0 : strength <= 1 ? strength * loud : strength * loud / (1 + (strength - 1) * loud);
    }
}

/// <summary>How the person wants Cloudive to look. What's on the screen keeps the one it was made with.</summary>
/// <param name="Turn">How far its colors are from the usual blue, in degrees.</param>
/// <param name="Strength">How colorful it is, compared to that.</param>
/// <param name="Corners">How round everything is, as a percentage of the usual.</param>
/// <param name="Text">How large what's written and answered is, likewise.</param>
/// <param name="Ball">How large the ball of light in Live is, likewise.</param>
internal sealed record Style(Shades Shades, double Turn, double Strength, int Corners, int Text, int Ball, BallMoves Moves)
{
    /// <summary>What to call each color, and how to get there from the usual blue.</summary>
    public static readonly (Accent Accent, string Name, double Hue, double Strength)[] Accents =
    [
        (Accent.Sky, "Sky blue", Tint.Sky, 1), (Accent.Violet, "Violet", 295, 1.1), (Accent.Rose, "Rose", 350, 1.1), (Accent.Copper, "Copper", 55, 0.9),
        (Accent.Meadow, "Meadow green", 150, 1), (Accent.Sea, "Sea green", 195, 0.9), (Accent.Slate, "Slate gray", Tint.Sky, 0.2),
    ];

    /// <summary>Whether this phone makes colors from its wallpaper.</summary>
    public static bool HasWallpaper => OperatingSystem.IsAndroidVersionAtLeast(31);

    /// <summary>The one in the settings.</summary>
    public static Style Now => PhoneSettings.Current is var s ? Of(s.Shades, s.Accent, s.Corners, s.TextSize, s.BallSize, new BallMoves(s.BallShape, s.BallStrength, s.BallSpeed)) : null!;

    public static Style Of(Shades shades, Accent accent, int corners, int text, int ball, BallMoves moves)
    {
        var (turn, strength) = (0.0, 1.0);
        if (accent == Accent.Wallpaper && OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            var from = Application.Context.GetColor(Android.Resource.Color.SystemAccent1500);
            // A gray wallpaper makes for a gray Cloudive, but none makes it glaring.
            (turn, strength) = (Tint.HueOf(from) - Tint.Sky, Math.Clamp(Tint.StrengthOf(from) / 0.14, 0, 1.1));
        }
        else if (Accents.FirstOrDefault(a => a.Accent == accent) is { Name: not null } known) (turn, strength) = (known.Hue - Tint.Sky, known.Strength);
        return new Style(shades, turn, strength, corners, text, ball, moves);
    }

    /// <summary>Whether it's dark, or null if that's up to the phone.</summary>
    private bool? Dark => Shades switch { Shades.Light => false, Shades.Dark or Shades.Black => true, _ => null };

    private readonly ConcurrentDictionary<int, int> _dyed = new();
    // What it has worked out so far doesn't make it another one.
    public bool Equals(Style? other) => other is not null && (Shades, Turn, Strength, Corners, Text, Ball, Moves) == (other.Shades, other.Turn, other.Strength, other.Corners, other.Text, other.Ball, other.Moves);
    public override int GetHashCode() => HashCode.Combine(Shades, Turn, Strength, Corners, Text, Ball, Moves);

    /// <summary>What one of the usual blues is in this.</summary>
    public Color Dye(Color usual) => new(Turn == 0 && Strength == 1 ? usual.ToArgb() : _dyed.GetOrAdd(usual.ToArgb(), color => Tint.Turn(color, Turn, Strength)));

    /// <summary>One of Cloudive's own colors.</summary>
    public Color Paint(Context context, int color)
    {
        // These mean something, whatever color the rest is.
        if (color == Resource.Color.coral || color == Resource.Color.sun || color == Resource.Color.sun_deep) return new Color(context.GetColor(color));
        if (Shades == Shades.Black)
        {
            if (color == Resource.Color.surface) return Color.Black;
            if (color == Resource.Color.haze) return Dye(new Color(0x14, 0x1C, 0x26));
            if (color == Resource.Color.pressed) return Dye(new Color(0x28, 0x36, 0x47));
            if (color == Resource.Color.line) return Dye(new Color(0x2D, 0x3C, 0x4E));
        }
        return Dye(new Color(context.GetColor(color)));
    }

    /// <summary>What to make views with that are to look like this.</summary>
    public Context On(Context context)
    {
        var look = new Configuration(context.Resources!.Configuration);
        if (Dark is { } dark) look.UiMode = look.UiMode & ~UiMode.NightMask | (dark ? UiMode.NightYes : UiMode.NightNo);
        return new Dressed(context.CreateConfigurationContext(look)!, this);
    }

    /// <summary>What an activity has to have changed about the phone's own configuration, if anything.</summary>
    public Configuration? Change => Dark is { } dark
        // Otherwise it would also stand for letters of the usual size.
        ? new Configuration { FontScale = 0, UiMode = dark ? UiMode.NightYes : UiMode.NightNo } : null;

    private sealed class Dressed(Context context, Style style) : ContextWrapper(context), IDressed
    {
        public Style Style => style;
    }
}

/// <summary>A context that knows what its views are to look like.</summary>
internal interface IDressed
{
    Style Style { get; }
}

/// <summary>A page that looks the way the person wants.</summary>
public abstract class DressedActivity : Activity, IDressed
{
    private Style? _style;
    Style IDressed.Style => _style ??= Style.Now;

    protected override void AttachBaseContext(Context? context)
    {
        base.AttachBaseContext(context);
        _style = Style.Now;
        if (_style.Change is { } change) ApplyOverrideConfiguration(change);
    }

    /// <summary>Starts over if something else was chosen since this was opened.</summary>
    protected bool Restyle()
    {
        if (((IDressed)this).Style == Style.Now) return false;
        Recreate();
        return true;
    }
}
