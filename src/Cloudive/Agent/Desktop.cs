using Cloudive.Native;

namespace Cloudive.Agent;

public enum Speed { Deliberate, Balanced, Fast }

/// <summary>The computer as the agent loop sees it. Tests swap in a fake.</summary>
public interface IDesktop
{
    ScreenView View { get; }
    /// <summary>Picks the monitor to work on for the task that is starting.</summary>
    void SelectScreen();
    Task<Shot> CaptureAsync(CancellationToken ct);
    /// <summary>Waits for the screen to stop changing, then captures it.</summary>
    Task<Shot> CaptureSettledAsync(CancellationToken ct);
    /// <summary>Captures part of the screen at full detail. The corners are in screenshot pixels.</summary>
    Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct);
    Task<ActionTarget> InspectAsync(ComputerAction action);
    Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct);
    Px Cursor { get; }
    void ReleaseAll();
}
