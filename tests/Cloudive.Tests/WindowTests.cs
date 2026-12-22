using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cloudive.Agent;
using Cloudive.UI;

namespace Cloudive.Tests;

/// <summary>
/// Lays out every window and state without showing any of them, which catches XAML that only fails at run time.
/// Set CLOUDIVE_RENDER to a folder to save pictures, since the real windows are hidden from screen capture.
/// </summary>
public class WindowTests
{
    private static readonly string? Folder = Environment.GetEnvironmentVariable("CLOUDIVE_RENDER") is { Length: > 0 } f ? f : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public bool Icon; public int X, Y; public nint Mask, Color; }
    [DllImport("user32.dll")] private static extern bool GetIconInfo(nint icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DestroyCursor(nint cursor);

    [Fact]
    public void Every_window_lays_out()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { LayOut(); }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        Assert.Null(failure);
    }

    private static void LayOut()
    {
        Motion.Enabled = false;
        // The real one, so that its resources are set up as they are in use. Without Run, it doesn't start.
        var app = new App();
        app.InitializeComponent();

        var settings = new AppSettings();
        var bar = new BarWindow(settings);
        var idle = Save(bar, "bar-idle");
        bar.Input.Text = "Find the cheapest flight to Lisbon in March";
        Assert.True(bar.SendButton.IsEnabled);
        Save(bar, "bar-typed");
        bar.Input.Clear();
        bar.ShowSetup();
        Save(bar, "bar-setup");
        bar.SetAsked("Reply to Priya that I'm running ten minutes late, then put the meeting in my calendar");
        bar.SetStatus(new AgentStatus(AgentPhase.Thinking, "Thinking"));
        Save(bar, "bar-thinking");
        bar.SetStatus(new AgentStatus(AgentPhase.Acting, "Typing"));
        bar.ShowReply("Opening your inbox and finding Priya's message.");
        Assert.Equal(Visibility.Collapsed, bar.SendButton.Visibility);
        var working = Save(bar, "bar-working");
        bar.SetStatus(new AgentStatus(AgentPhase.Confirming, "Needs your OK"));
        bar.ShowQuestion("Send \"Running 10 minutes late, sorry!\" to Priya Shah?");
        Save(bar, "bar-confirm");
        AssertCardFits(bar);
        bar.ConfirmButtons.Visibility = Visibility.Collapsed;
        bar.SetStatus(new AgentStatus(AgentPhase.TakenOver, "You're in control"));
        Save(bar, "bar-takeover");
        bar.SetStatus(new AgentStatus(AgentPhase.Idle, "Ready"));
        bar.ClearCard();
        Assert.Equal(0, bar.Card.Height);
        // A long answer has to scroll inside the card, not push the bar out of its window.
        bar.ShowReply(string.Join(" ", Enumerable.Repeat("A long answer that goes on for quite a while.", 60)));
        bar.ShowQuestion(bar.ReplyText.Text);
        Save(bar, "bar-long");
        AssertCardFits(bar);
        Assert.InRange(bar.Shell.ActualHeight, 100, bar.Height - bar.Shell.Margin.Bottom - bar.Shell.Margin.Top);

        Save(new SettingsWindow(settings), "settings");
        // Tall enough to show everything without scrolling, with a provider that needs a key.
        settings.ActiveProvider = "custom";
        Save(new SettingsWindow(settings) { Height = 1640 }, "settings-all");
        AssertSameKeys();
        // Switching has to reach windows that already exist.
        var open = new SettingsWindow(settings) { Height = 1740 };
        bar.ConfirmButtons.Visibility = Visibility.Collapsed;
        bar.SetAsked("Put on some rainy day jazz");
        bar.SetStatus(new AgentStatus(AgentPhase.Thinking, "Thinking"));
        var day = Save(bar, "bar-day");
        Skin.Apply(Appearance.Dark);
        var night = Save(bar, "bar-night");
        Assert.True(Brightness(day) > 180);
        Assert.InRange(Brightness(night), 30, 90);
        bar.SetStatus(new AgentStatus(AgentPhase.Acting, "Clicking"));
        bar.ShowReply("Opening your music app.");
        var workingAtNight = Save(bar, "bar-night-working");
        bar.SetStatus(new AgentStatus(AgentPhase.Confirming, "Needs your OK"));
        bar.ShowQuestion("Send \"Running 10 minutes late, sorry!\" to Priya Shah?");
        Save(bar, "bar-night-confirm");
        bar.ConfirmButtons.Visibility = Visibility.Collapsed;
        bar.SetStatus(new AgentStatus(AgentPhase.Idle, ""));
        bar.ShowReply("Couldn't reach the AI. Check your internet connection.", isError: true);
        Save(bar, "bar-night-error");
        Save(open, "settings-night");
        open.Height = 760;
        Save(open, "settings-night-top");
        SaveScene(workingAtNight, "scene-night");
        Skin.Apply(Appearance.Light);

        SaveCursor();
        SaveScene(working);
        SaveScene(working, "scene-dimmest", EdgeGlow.Dimmest);
        Assert.NotNull(idle);
        FilmWeather();
    }

    /// <summary>Lets the icon's animations really run, still without showing anything. Each change of weather has to end up looking different.</summary>
    private static void FilmWeather()
    {
        Motion.Enabled = true;
        var bar = new BarWindow(new AppSettings());
        bar.SetAsked("Put on some rainy day jazz");
        var (last, frame) = (new byte[0], 0);
        foreach (var (phase, text) in new[]
        {
            (AgentPhase.Idle, ""), (AgentPhase.Thinking, "Thinking"), (AgentPhase.Acting, "Clicking"),
            (AgentPhase.Thinking, "Thinking"), (AgentPhase.Confirming, "Needs your OK"), (AgentPhase.Idle, ""),
        })
        {
            bar.SetStatus(new AgentStatus(phase, text));
            // Pictures take a while, so only take enough to look at when somebody wants them.
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < (Folder is null ? 500 : 2600);)
            {
                Wait(Folder is null ? 500 : 40);
                if (Folder is not null) Render((FrameworkElement)bar.Content, null, bar.Width, bar.Height, 1, $"film-{frame++:000}");
            }
            var now = Pixels(bar.SkyIcon);
            Assert.False(now.SequenceEqual(last), $"The icon didn't change for {phase}.");
            last = now;
        }
    }

    private static void Wait(int milliseconds)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static byte[] Pixels(FrameworkElement element)
    {
        element.Measure(new Size(44, 44));
        element.Arrange(new Rect(0, 0, 44, 44));
        var bitmap = new RenderTargetBitmap(44, 44, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new byte[44 * 44 * 4];
        bitmap.CopyPixels(pixels, 44 * 4, 0);
        return pixels;
    }

    private static void AssertSameKeys()
    {
        static IEnumerable<string> Keys(string name) =>
            new ResourceDictionary { Source = new Uri($"pack://application:,,,/Cloudive;component/UI/{name}.xaml") }.Keys.Cast<object>().Select(k => k.ToString()!).Order();
        Assert.Equal(Keys("Day"), Keys("Night"));
    }

    /// <summary>How light the bar is near its bottom edge, from 0 to 255.</summary>
    private static double Brightness(BitmapSource bar)
    {
        var pixels = new byte[4];
        bar.CopyPixels(new Int32Rect(bar.PixelWidth / 2, bar.PixelHeight - 80, 1, 1), pixels, 4, 0);
        return (pixels[0] + pixels[1] + pixels[2]) / 3.0;
    }

    /// <summary>The buttons are at the bottom of the card, so a card that is too short hides them.</summary>
    private static void AssertCardFits(BarWindow bar)
    {
        Assert.True(bar.ApproveButton.IsArrangeValid && bar.ApproveButton.ActualHeight > 0);
        Assert.Equal(bar.CardBody.ActualHeight, bar.Card.ActualHeight, 1.0);
    }

    private static void SaveCursor()
    {
        foreach (var size in new[] { 32, 48, 64 })
        {
            var cursor = BlueCursor.Create(size);
            Assert.NotEqual(0, cursor);
            Assert.True(GetIconInfo(cursor, out var info));
            Assert.False(info.Icon);
            Assert.Equal((size / 8, size / 8), (info.X, info.Y));
            DestroyCursor(cursor);
        }
        if (Folder is not null) File.WriteAllBytes(Path.Combine(Folder, "cursor.png"), BlueCursor.Png(256));
    }

    /// <summary>A mock desktop with everything that shows while the agent is in control.</summary>
    private static void SaveScene(BitmapSource bar, string name = "scene", double glow = 1)
    {
        var screen = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var places = Enum.GetValues<EdgeGlow.Edge>().Select(e => (Edge: e, At: EdgeGlow.Place(e, screen))).ToList();
        // The strips meet exactly, without gaps or overlaps that would show as lines.
        Assert.Equal(1920 * 1080 - (1920 - 2 * 54) * (1080 - 2 * 54), places.Sum(p => p.At.Width * p.At.Height));

        var canvas = new Canvas { Width = 1920, Height = 1080, Background = new LinearGradientBrush(Color.FromRgb(0x2B, 0x35, 0x47), Color.FromRgb(0x4B, 0x5A, 0x73), 60) };
        void Add(FrameworkElement element, double x, double y, double width, double height)
        {
            (element.Width, element.Height) = (width, height);
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            canvas.Children.Add(element);
        }
        Add(new Border { Background = Brushes.WhiteSmoke, CornerRadius = new CornerRadius(8) }, 360, 150, 1000, 620);
        foreach (var (edge, at) in places)
        {
            var strip = EdgeGlow.NewStrip(edge);
            strip.Children[0].Opacity = glow;
            Add(strip, at.X, at.Y, at.Width, at.Height);
        }
        Add(new Image { Source = bar }, 960 - bar.Width / 2, 1032 - bar.Height, bar.Width, bar.Height);
        var cursor = new BitmapImage();
        cursor.BeginInit();
        cursor.StreamSource = new MemoryStream(BlueCursor.Png(32));
        cursor.EndInit();
        Add(new Image { Source = cursor }, 820, 430, 32, 32);
        Render(canvas, null, 1920, 1080, 1, name);
    }

    private static BitmapSource Save(Window window, string name) =>
        Render((FrameworkElement)window.Content, window.Background, window.Width, window.Height, 2, name);

    private static BitmapSource Render(FrameworkElement content, Brush? background, double width, double height, int scale, string name)
    {
        var area = new Rect(0, 0, width, height);
        // Twice, because some bindings only have a size to work with after the first pass.
        for (var pass = 0; pass < 2; pass++)
        {
            content.InvalidateMeasure();
            content.Measure(area.Size);
            content.Arrange(area);
            content.UpdateLayout();
        }
        var backdrop = new DrawingVisual();
        using (var context = backdrop.RenderOpen()) context.DrawRectangle(background, null, area);
        var bitmap = new RenderTargetBitmap((int)width * scale, (int)height * scale, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(backdrop);
        bitmap.Render(content);
        if (Folder is null) return bitmap;

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Folder, name + ".png"));
        encoder.Save(file);
        return bitmap;
    }
}
