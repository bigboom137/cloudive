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
    /// <summary>Has the system do something without touching the screen, and returns what came of it. Only for a device that has <see cref="Device.Tools"/>.</summary>
    Task<string> UseSystemAsync(ComputerAction action, CancellationToken ct) => throw new ArgumentException($"This {Device.Name} can't do that.");
    Px Cursor { get; }
    void ReleaseAll();
}
