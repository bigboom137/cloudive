namespace Cloudive.UI;

/// <summary>
/// Turns one color into another of the same family. Everything Cloudive shows was picked in sky blue. Another color to
/// have it in is the same turn for all of them, which leaves each as light as it was, so that what could be read on
/// what still can.
/// </summary>
public static class Tint
{
    /// <summary>The hue of the usual blue, in degrees, as <see cref="HueOf"/> counts them.</summary>
    public const double Sky = 247;

    /// <param name="argb">The color, with its opacity, which stays as it is.</param>
    /// <param name="turn">How far to go around the color wheel, in degrees.</param>
    /// <param name="strength">How colorful it is, compared to before. 0 is gray.</param>
    public static int Turn(int argb, double turn, double strength = 1)
    {
        if (turn == 0 && strength == 1) return argb;
        var (_, chroma, hue) = Read(argb);
        var wanted = Brightness(argb);
        double low = 0, high = 1;
        var found = argb;
        // The same lightness isn't quite as bright in every hue, so it's the brightness that's looked for.
        for (var i = 0; i < 18; i++)
        {
            var lightness = (low + high) / 2;
            found = Write(lightness, chroma * strength, hue + turn);
            if (Brightness(found) < wanted) low = lightness;
            else high = lightness;
        }
        return argb & unchecked((int)0xFF000000) | found & 0xFFFFFF;
    }

    public static double HueOf(int argb) => Read(argb).Hue;

    /// <summary>How colorful it is. The usual blue is about 0.14.</summary>
    public static double StrengthOf(int argb) => Read(argb).Chroma;

    /// <summary>How well one can be read on the other, from 1 to 21. Text takes 4.5.</summary>
    public static double Contrast(int one, int other)
    {
        var (a, b) = (Brightness(one), Brightness(other));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Brightness(int argb)
    {
        var (r, g, b) = Linear(argb);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    // ----- Oklab, in which colors that are as far apart look about as different

    private static (double R, double G, double B) Linear(int argb)
    {
        static double Open(int part) => part / 255.0 is var x && x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        return (Open(argb >> 16 & 255), Open(argb >> 8 & 255), Open(argb & 255));
    }

    private static (double Lightness, double Chroma, double Hue) Read(int argb)
    {
        var (r, g, b) = Linear(argb);
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        var x = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        var y = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s, Math.Sqrt(x * x + y * y), (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360);
    }

    /// <summary>As colorful as it's meant to be, or else as a screen can show.</summary>
    private static int Write(double lightness, double chroma, double hue)
    {
        var (x, y) = (Math.Cos(hue * Math.PI / 180), Math.Sin(hue * Math.PI / 180));
        (double R, double G, double B) At(double c)
        {
            var l = Math.Pow(lightness + 0.3963377774 * c * x + 0.2158037573 * c * y, 3);
            var m = Math.Pow(lightness - 0.1055613458 * c * x - 0.0638541728 * c * y, 3);
            var s = Math.Pow(lightness - 0.0894841775 * c * x - 1.2914855480 * c * y, 3);
            return (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s, -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s, -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
        }
        static bool Shows((double R, double G, double B) c) => Math.Min(c.R, Math.Min(c.G, c.B)) > -0.0005 && Math.Max(c.R, Math.Max(c.G, c.B)) < 1.0005;
        if (!Shows(At(chroma)))
        {
            double low = 0, high = chroma;
            for (var i = 0; i < 14; i++)
            {
                var half = (low + high) / 2;
                if (Shows(At(half))) low = half;
                else high = half;
            }
            chroma = low;
        }
        static int Close(double x) => (int)Math.Round(255 * Math.Clamp(x <= 0.0031308 ? 12.92 * x : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055, 0, 1));
        var (r, g, b) = At(chroma);
        return unchecked((int)0xFF000000) | Close(r) << 16 | Close(g) << 8 | Close(b);
    }
}
