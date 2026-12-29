using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Providers;
using Xunit.Abstractions;

namespace Cloudive.Tests;

// A real run, on a screen that Windows draws.
public partial class ClaudePlanTests
{
    /// <summary>
    /// A real run on the plan Claude Code is signed in with, set off by CLOUDIVE_PLAN=1. It uses a little of the
    /// plan's limits. The screen is a drawing, so nothing touches the real desktop.
    /// </summary>
    [Fact]
    public async Task Real_claude_fills_in_a_drawn_form()
    {
        if (Environment.GetEnvironmentVariable("CLOUDIVE_PLAN") != "1") return;
        output.WriteLine(await ClaudeCode.CheckAsync(default));

        var desktop = new DrawnDesktop(output);
        using var conversation = new ClaudePlanConversation("sonnet", Prompts.System(""), Speed.Fast);
        var session = new AgentSession(desktop, _ui, new AgentOptions { MaxSteps = 12 }, () => conversation);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await session.SubmitAsync("Put Ada in the first name field, tick the newsletter box, then save the form.").WaitAsync(TimeSpan.FromMinutes(3));
        output.WriteLine($"Task: {clock.Elapsed.TotalSeconds:F1}s. Said: {string.Join(" / ", _ui.Said)} Answer: {string.Join(" / ", _ui.Answers)} Failures: {string.Join(" / ", _ui.Failures)}");
        Assert.Empty(_ui.Failures);
        Assert.Equal(("Ada", true, true), (desktop.Name, desktop.Ticked, desktop.Saved));

        // Interrupt a real reply, then check that it still knows what happened earlier.
        clock.Restart();
        _ui.Said.Clear();
        _ui.Answers.Clear();
        var run = session.SubmitAsync("Describe everything on the screen in detail.");
        await Task.Delay(1500);
        _ = session.SubmitAsync("Never mind that. Without using any tools, which first name did you type earlier? One word.");
        await run.WaitAsync(TimeSpan.FromMinutes(2));
        output.WriteLine($"Redirect: {clock.Elapsed.TotalSeconds:F1}s. Said: {string.Join(" / ", _ui.Said)} Answer: {string.Join(" / ", _ui.Answers)} Failures: {string.Join(" / ", _ui.Failures)}");
        Assert.Empty(_ui.Failures);
        Assert.Contains("Ada", Assert.Single(_ui.Answers));
    }

    /// <summary>A pretend screen with a small form on it, which reacts to clicks and typing.</summary>
    private sealed class DrawnDesktop(ITestOutputHelper output) : IDesktop
    {
        private static readonly Rectangle Box = new(640, 330, 260, 30), Tick = new(640, 392, 16, 16), Save = new(812, 440, 88, 32);
        private bool _focused;
        public string Name { get; private set; } = "";
        public bool Ticked { get; private set; }
        public bool Saved { get; private set; }

        public ScreenView View { get; } = new(new Rectangle(0, 0, 1568, 882), 1568);
        public Px Cursor => new(0, 0);
        public void SelectScreen() { }
        public void ReleaseAll() { }
        public Task<Shot> CaptureAsync(CancellationToken ct) => Task.FromResult(Capture());
        public Task<Shot> CaptureSettledAsync(CancellationToken ct) => CaptureAsync(ct);
        public Task<Shot> CaptureCloseUpAsync(Px a, Px b, CancellationToken ct) => throw new ArgumentException("There's no zoom here.");
        public Task<ActionTarget> InspectAsync(ComputerAction action) => Task.FromResult(new ActionTarget("form", ""));

        public Task PerformAsync(ComputerAction action, Speed speed, CancellationToken ct)
        {
            output.WriteLine($"{action.Kind} {action.At} {action.Text}");
            if (action is { Kind: ActionKind.Click, At: { } p })
            {
                _focused = Box.Contains(p.X, p.Y);
                if (Rectangle.Inflate(Tick, 4, 4).Contains(p.X, p.Y) || new Rectangle(Tick.Right, Tick.Y - 4, 170, 24).Contains(p.X, p.Y)) Ticked = !Ticked;
                if (Save.Contains(p.X, p.Y)) Saved = true;
            }
            if (action.Kind == ActionKind.Type && _focused) Name += action.Text;
            return Task.CompletedTask;
        }

        public Shot Capture()
        {
            using var bitmap = new Bitmap(1568, 882, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(bitmap);
            using var font = new Font("Segoe UI", 11);
            g.Clear(Color.SteelBlue);
            g.FillRectangle(Brushes.White, 600, 250, 340, 260);
            g.DrawString("Sign-up form", font, Brushes.Black, 612, 262);
            g.DrawString("First name", font, Brushes.Black, 636, 306);
            g.DrawRectangle(_focused ? Pens.Blue : Pens.Gray, Box);
            g.DrawString(Name, font, Brushes.Black, Box.X + 4, Box.Y + 4);
            g.DrawRectangle(Pens.Black, Tick);
            if (Ticked) g.DrawString("✓", font, Brushes.Black, Tick.X - 2, Tick.Y - 4);
            g.DrawString("Send me the newsletter", font, Brushes.Black, Tick.Right + 6, Tick.Y - 3);
            g.FillRectangle(Brushes.LightGray, Save);
            g.DrawString("Save", font, Brushes.Black, Save.X + 24, Save.Y + 5);
            if (Saved) g.DrawString("Saved!", font, Brushes.Green, 640, 446);
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            return new Shot(stream.ToArray(), "image/png", 1568, 882);
        }
    }
}
