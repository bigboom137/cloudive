namespace Cloudive.Agent;

/// <summary>
/// What's left when the AI mustn't see or touch the screen, such as while a phone is locked. It isn't told about anything
/// else, and <see cref="AgentSession"/> turns down whatever it asks for beyond this.
/// </summary>
/// <param name="System">What the AI is told instead of the usual.</param>
public sealed record Limits(string System, IReadOnlyList<SystemTool> Tools)
{
    public bool Allow(ComputerAction action) => action is { Kind: ActionKind.System, Tool: { } tool } && Tools.Contains(tool);
}
