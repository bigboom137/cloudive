using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Cloudive.Native;
using Condition = System.Windows.Automation.Condition;

namespace Cloudive.Tests;

/// <summary>
/// Runs the real Cloudive.exe against a real window, with only the model scripted. It takes over the mouse for
/// several seconds, so it does nothing unless CLOUDIVE_LIVE is set to a folder for the screenshots the model got.
/// </summary>
public class LiveTests
{
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint value);

    private Window _window = null!;
    private TextBox _box = null!;
    private CheckBox _bold = null!;
    private Slider _slider = null!;
    private Button _send = null!;
    private int _sent;

    [Fact]
    public async Task Operates_a_real_window()
    {
        if (Environment.GetEnvironmentVariable("CLOUDIVE_LIVE") is not { Length: > 0 } folder) return;
        SetProcessDpiAwarenessContext(-4);
        ShowTarget();

        using var server = new FakeServer();
        var (box, bold, send) = (Middle(_box), Middle(_bold), Middle(_send));
        var (from, to) = _slider.Dispatcher.Invoke(() => (Screen(_slider, 7, 10), Screen(_slider, _slider.ActualWidth - 1, 10)));

        server.Reply(Calls("Filling in the form.",
            $$"""{"action":"click","x":{{box.X}},"y":{{box.Y}}},{"action":"type","text":"Héllo ✓ wörld"},{"action":"key","text":"ctrl+a"},{"action":"type","text":"Replaced: Ünïcode ✓"},{"action":"click","x":{{bold.X}},"y":{{bold.Y}}},{"action":"drag","x":{{from.X}},"y":{{from.Y}},"to_x":{{to.X}},"to_y":{{to.Y}}}"""));
        server.Reply(Calls("", $$"""{"action":"click","x":{{send.X}},"y":{{send.Y}}}"""));
        server.Reply(Calls("", $$"""{"action":"zoom","x":{{box.X - 100}},"y":{{box.Y - 40}},"to_x":{{box.X + 100}},"to_y":{{box.Y + 40}}}"""));
        server.Reply("""{"choices":[{"message":{"role":"assistant","content":"Finished."}}]}""");

        var data = Directory.CreateTempSubdirectory("cloudive-live");
        await File.WriteAllTextAsync(Path.Combine(data.FullName, "settings.json"), JsonSerializer.Serialize(new
        {
            ActiveProvider = "custom",
            Shortcut = "Ctrl+Alt+Shift+F11",
            Providers = new[] { new { Id = "custom", Name = "Test", Protocol = "ChatCompletions", BaseUrl = server.Url + "/v1", Model = "m", Coordinates = "Pixels", MaxImageEdge = 4000 } },
        }));
        using var app = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Cloudive.exe")) { Environment = { ["CLOUDIVE_DATA"] = data.FullName } })!;
        try
        {
            var bar = await FindAsync(AutomationElement.RootElement, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id), new PropertyCondition(AutomationElement.NameProperty, "Cloudive")), TreeScope.Children);
            var input = await FindAsync(bar, Named("Message to Cloudive"));
            ((ValuePattern)input.GetCurrentPattern(ValuePattern.Pattern)).SetValue("Fill in the form and send it");
            _window.Dispatcher.Invoke(_window.Activate);
            Press(await FindAsync(bar, Named("Send to Cloudive")));

            var yes = await FindAsync(bar, Named("Yes, go ahead"), seconds: 20);
            Assert.Equal(0, _sent);
            Press(yes);
            // The answer at the end has a window of its own.
            var window = await FindAsync(AutomationElement.RootElement, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id), Named("Cloudive's answer")), TreeScope.Children, seconds: 20);
            var answer = await FindAsync(window, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
            Assert.Equal("Finished.", ((TextPattern)answer.GetCurrentPattern(TextPattern.Pattern)).DocumentRange.GetText(-1).Trim());

            _window.Dispatcher.Invoke(() =>
            {
                Assert.Equal("Replaced: Ünïcode ✓", _box.Text);
                Assert.True(_bold.IsChecked);
                Assert.Equal(_slider.Maximum, _slider.Value);
            });
            Assert.Equal(1, _sent);
        }
        finally
        {
            app.Kill();
            await app.WaitForExitAsync();
            data.Delete(recursive: true);
            _window.Dispatcher.InvokeShutdown();
            SaveScreenshots(server, folder);
        }
    }

    /// <summary>The model is a stand-in here too, so nothing the microphone picks up goes anywhere.</summary>
    [Fact]
    public async Task Shortcuts_open_and_hide_the_bar()
    {
        if (Environment.GetEnvironmentVariable("CLOUDIVE_LIVE") is not { Length: > 0 } folder) return;
        SetProcessDpiAwarenessContext(-4);
        using var server = new FakeServer();
        var data = Directory.CreateTempSubdirectory("cloudive-live");
        await File.WriteAllTextAsync(Path.Combine(data.FullName, "settings.json"), JsonSerializer.Serialize(new
        {
            ActiveProvider = "custom",
            Shortcut = "Ctrl+Alt+Shift+F11",
            TypeShortcut = "Ctrl+Alt+Shift+F10",
            BarPlace = "TopRight",
            BarSize = 80,
            Providers = new[] { new { Id = "custom", Name = "Test", Protocol = "ChatCompletions", BaseUrl = server.Url + "/v1", Model = "m", Coordinates = "Pixels", MaxImageEdge = 4000 } },
        }));
        using var app = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Cloudive.exe")) { Environment = { ["CLOUDIVE_DATA"] = data.FullName } })!;
        var log = new List<string>();
        try
        {
            var mine = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id), new PropertyCondition(AutomationElement.NameProperty, "Cloudive"));
            await FindAsync(AutomationElement.RootElement, mine, TreeScope.Children);
            await Task.Delay(1000);
            var keys = new InputSender();
            foreach (var (key, showing, talking) in new[]
            {
                // It opens ready for typing.
                ("f10", false, false), ("f11", true, true), ("f11", false, false), ("f11", true, true),
                ("f10", true, false), ("f11", true, true), ("f10", true, false), ("f10", false, false),
            })
            {
                keys.PressChord(KeyNames.ParseChord("ctrl+alt+shift+" + key));
                await Task.Delay(700);
                var bar = AutomationElement.RootElement.FindFirst(TreeScope.Children, mine);
                Assert.Equal(showing, bar is not null);
                if (bar is null) { log.Add($"{key}: hidden"); continue; }
                var words = bar.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().Select(t => t.Current.Name).ToList();
                var at = bar.Current.BoundingRectangle;
                log.Add($"{key}: at {at}, says {string.Join(" / ", words)}");
                Assert.Equal(System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea.Right, at.Right, 20.0);
                // A PC without a microphone says so instead.
                var typing = bar.FindFirst(TreeScope.Descendants, Named("Message to Cloudive")) is not null;
                var trouble = AutomationElement.RootElement.FindFirst(TreeScope.Children, CaptionsOf(app))
                    ?.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().Select(t => t.Current.Name).FirstOrDefault();
                log.Add($"  {(typing ? "for typing" : "a circle")}, caption: {trouble}");
                Assert.True(typing != talking || (talking && trouble?.Contains("microphone") == true), string.Join("\n", log));
                // Typing should work right away, without a click first.
                if (!talking) Assert.True(bar.FindFirst(TreeScope.Descendants, Named("Message to Cloudive")).Current.HasKeyboardFocus, string.Join("\n", log));
            }
        }
        finally
        {
            app.Kill();
            await app.WaitForExitAsync();
            data.Delete(recursive: true);
            Directory.CreateDirectory(folder);
            await File.WriteAllLinesAsync(Path.Combine(folder, "shortcuts.txt"), log);
        }
    }

    private void ShowTarget()
    {
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            _box = new TextBox { Margin = new Thickness(12), FontSize = 18 };
            _bold = new CheckBox { Content = "Bold", Margin = new Thickness(12) };
            _slider = new Slider { Margin = new Thickness(12), Width = 260, Maximum = 10 };
            _send = new Button { Content = "Send", Margin = new Thickness(12), Padding = new Thickness(12) };
            _send.Click += (_, _) => _sent++;
            _window = new Window { Title = "Target", Width = 420, Height = 320, Left = 300, Top = 200, Topmost = true, Content = new StackPanel { Children = { _box, _bold, _slider, _send } } };
            _window.ContentRendered += (_, _) => ready.Set();
            _window.Show();
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
    }

    private static Px Screen(UIElement element, double x, double y)
    {
        var p = element.PointToScreen(new Point(x, y));
        return new Px((int)p.X, (int)p.Y);
    }

    private static Px Middle(FrameworkElement element) => element.Dispatcher.Invoke(() => Screen(element, Math.Min(20, element.ActualWidth / 2), element.ActualHeight / 2));

    private static string Calls(string say, string actions) => new JsonObject
    {
        ["choices"] = new JsonArray(new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = say,
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = "c", ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = "computer", ["arguments"] = $$"""{"actions":[{{actions}}]}""" },
                }),
            },
        }),
    }.ToJsonString();

    private static AndCondition CaptionsOf(Process app) =>
        new(new PropertyCondition(AutomationElement.ProcessIdProperty, app.Id), new PropertyCondition(AutomationElement.NameProperty, "Cloudive captions"));

    private static PropertyCondition Named(string name) => new(AutomationElement.NameProperty, name);
    private static void Press(AutomationElement button) => ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    private static async Task<AutomationElement> FindAsync(AutomationElement root, Condition condition, TreeScope scope = TreeScope.Descendants, int seconds = 15)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; await Task.Delay(100))
            if (root.FindFirst(scope, condition) is { } found) return found;
        throw new TimeoutException(((condition as PropertyCondition)?.Value ?? "One of Cloudive's windows") + " never appeared.");
    }

    private static void SaveScreenshots(FakeServer server, string folder)
    {
        Directory.CreateDirectory(folder);
        var n = 0;
        File.WriteAllLines(Path.Combine(folder, "log.txt"), (server.Requests.LastOrDefault().Body?["messages"]?.AsArray() ?? []).Select(m => $"{m!["role"]}: {(m["content"] is JsonArray a ? a[0]!["text"] : m["content"])}"));
        foreach (var message in server.Requests.LastOrDefault().Body?["messages"]?.AsArray() ?? [])
        {
            if (message!["content"] is not JsonArray parts) continue;
            foreach (var url in parts.Select(p => p!["image_url"]?["url"]?.ToString()).OfType<string>())
                File.WriteAllBytes(Path.Combine(folder, $"seen-{++n}.jpg"), Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]));
        }
    }
}
