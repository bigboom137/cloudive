using System.Globalization;

namespace Cloudive.Agent;

/// <summary>Something the system can be asked to do directly, without anybody having to find it on the screen. Which ones there are depends on the device.</summary>
/// <param name="Status">What to show while it's being done. An input's name in braces stands for what the model gave.</param>
/// <param name="Shows">Whether it may change what's on the screen, which then has to be looked at.</param>
/// <param name="Changes">Whether it does more than find something out.</param>
public sealed record SystemTool(string Name, string Description, string Status, bool Shows, bool Changes, params SystemInput[] Inputs)
{
    /// <summary>Whether it opens something, which <see cref="RiskGuard"/> has to have a look at first, as it would before a click.</summary>
    public bool Opens { get; init; }
}

/// <param name="Whole">Whether it's a whole number rather than text.</param>
/// <param name="Otherwise">What it is when the model leaves it out, or null if it has to be there.</param>
public sealed record SystemInput(string Name, string Description, bool Whole = false, string? Otherwise = null, params string[] Choices)
{
    public string Type => Whole ? "integer" : "string";
}

/// <summary>A volume or brightness the way models give it.</summary>
internal static class Level
{
    /// <summary>What a request for a percentage comes to, whether it's a new value or a change to the one there is.</summary>
    public static (int Percent, bool Change) Read(string value, int now)
    {
        var text = value.Trim().TrimEnd('%').TrimEnd();
        if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) || Math.Abs((long)number) > 100)
            throw new ArgumentException($"\"{value}\" isn't a level. Give 0 to 100, or a change such as +15 or -15.");
        var change = text[0] is '+' or '-';
        return (Math.Clamp(change ? now + number : number, 0, 100), change);
    }
}
