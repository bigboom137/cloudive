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
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.Source = new Uri("pack://application:,,,/Cloudive;component/UI/Theme.xaml");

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
        SaveCursor();
        SaveScene(working);
        Assert.NotNull(idle);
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
    private static void SaveScene(BitmapSource bar)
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
        foreach (var (edge, at) in places) Add(EdgeGlow.NewStrip(edge), at.X, at.Y, at.Width, at.Height);
        Add(new Image { Source = bar }, 960 - bar.Width / 2, 1032 - bar.Height, bar.Width, bar.Height);
        var cursor = new BitmapImage();
        cursor.BeginInit();
        cursor.StreamSource = new MemoryStream(BlueCursor.Png(32));
        cursor.EndInit();
        Add(new Image { Source = cursor }, 820, 430, 32, 32);
        Render(canvas, null, 1920, 1080, 1, "scene");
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
