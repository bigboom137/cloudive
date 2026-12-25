namespace Cloudive.Agent;

/// <summary>Something the system can be asked to do directly, without anybody having to find it on the screen. Which ones there are depends on the device.</summary>
/// <param name="Status">What to show while it's being done.</param>
/// <param name="Shows">Whether it may change what's on the screen, which then has to be looked at.</param>
/// <param name="Changes">Whether it does more than find something out.</param>
public sealed record SystemTool(string Name, string Description, string Status, bool Shows, bool Changes, params SystemInput[] Inputs);

/// <param name="Whole">Whether it's a whole number rather than text.</param>
/// <param name="Otherwise">What it is when the model leaves it out, or null if it has to be there.</param>
public sealed record SystemInput(string Name, string Description, bool Whole = false, string? Otherwise = null, params string[] Choices)
{
    public string Type => Whole ? "integer" : "string";
}
