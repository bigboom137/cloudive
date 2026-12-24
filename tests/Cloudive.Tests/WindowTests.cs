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
        // The real one, so that its resources are set up as they are in use.
        var app = new App { Idle = true };
        app.InitializeComponent();

        var settings = new AppSettings();
        var bar = new BarWindow(settings);
        // For typing: short, and only as tall as its one row.
        Save(bar, "type-idle");
        Assert.Equal((BarWindow.TypingWidth, BarWindow.Circle), (bar.Shell.ActualWidth, bar.Shell.ActualHeight));
        Assert.False(bar.SendButton.IsEnabled);
        bar.Input.Text = "Find the cheapest flight to Lisbon in March";
        Assert.True(bar.SendButton.IsEnabled);
        Save(bar, "type-typed");
        bar.Input.Text = "Find the cheapest flight to Lisbon in March, but not one that leaves before nine in the morning or has more than one stop on the way there";
        Save(bar, "type-long");
        Assert.InRange(bar.Shell.ActualHeight, 60, 110);
        bar.Input.Clear();
        bar.ShowSetup();
        Save(bar, "type-setup");
        AssertCardFits(bar, bar.SetupButton);
        bar.CloseCard();
        bar.SetStatus(new AgentStatus(AgentPhase.Thinking, "Thinking"));
        Save(bar, "type-thinking");
        Assert.Equal(Visibility.Collapsed, bar.SendButton.Visibility);
        Assert.Equal("Thinking", bar.Placeholder.Text);
        // What it says is a caption, so the bar mustn't grow for it.
        bar.Remember("Opening your inbox and finding Priya's message.");
        Save(bar, "type-working");
        Assert.Equal(BarWindow.Circle, bar.Shell.ActualHeight);
        bar.SetStatus(new AgentStatus(AgentPhase.TakenOver, "You're in control"));
        Save(bar, "type-takeover");
        bar.SetStatus(new AgentStatus(AgentPhase.Confirming, "Needs your OK"));
        bar.ShowQuestion("Send \"Running 10 minutes late, sorry!\" to Priya Shah?");
        Save(bar, "type-confirm");
        AssertCardFits(bar, bar.ApproveButton);
        // A question can't be waved away by anything but an answer.
        bar.CloseCard();
        Save(bar, "type-confirm");
        AssertCardFits(bar, bar.ApproveButton);

        // Listening: a circle, unless there's something to show.
        bar = new BarWindow(settings);
        bar.SetVoice(true);
        bar.SetReady();
        var label = Save(bar, "talk-listening");
        Assert.InRange(bar.Shell.ActualWidth, 100, 135);
        AssertRowFits(bar);
        bar.SetVoice(false);
        bar.SetVoice(true);
        Save(bar, "talk-idle");
        Assert.Equal((BarWindow.Circle, BarWindow.Circle), (bar.Shell.ActualWidth, bar.Shell.ActualHeight));
        Assert.True(bar.InnerRing.Opacity > 0);
        bar.SetLevel(0.9);
        Save(bar, "talk-loud");
        bar.SetLevel(0);
        bar.SetHovered(true);
        Save(bar, "talk-hovered");
        AssertRowFits(bar);
        bar.SetHovered(false);
        foreach (var (phase, text, name) in new[]
        {
            (AgentPhase.Thinking, "Thinking", "thinking"), (AgentPhase.Acting, "Clicking", "working"), (AgentPhase.TakenOver, "You're in control", "takeover"),
        })
        {
            bar.SetStatus(new AgentStatus(phase, text));
            Save(bar, "talk-" + name);
            AssertRowFits(bar);
            Assert.InRange(bar.Shell.ActualWidth, 100, 320);
        }
        bar.SetStatus(new AgentStatus(AgentPhase.Confirming, "Needs your OK"));
        // A long question has to scroll inside the card, not push the buttons out of the window.
        bar.ShowQuestion(string.Join(" ", Enumerable.Repeat("A long question that goes on for quite a while.", 60)));
        Save(bar, "talk-confirm-long");
        AssertCardFits(bar, bar.ApproveButton);
        Assert.InRange(bar.Shell.ActualHeight, 100, bar.Height - 40);
        // Turning the microphone off turns the rings off too, whatever it heard last.
        bar.SetLevel(1);
        bar.SetVoice(false);
        bar.SetLevel(1);
        Assert.Equal((0.0, 0.0), (bar.InnerRing.Opacity, bar.OuterRing.Opacity));

        bar = new BarWindow(settings);
        WriteAnswers(settings);

        Save(new SettingsWindow(settings), "settings");
        // Tall enough to show everything without scrolling, with a provider that needs a key.
        settings.ActiveProvider = "custom";
        Save(new SettingsWindow(settings) { Height = 2100 }, "settings-all");
        var phones = new SettingsWindow(new AppSettings { PhoneLink = new() { Phones = [new("Pixel 9", ""), new("Old tablet", "")] } }) { Height = 2100 };
        phones.ShowPairing("K7QM-2XPA", "192.168.1.20");
        Save(phones, "settings-phone");
        AssertSameKeys();

        // Switching has to reach windows that already exist.
        var open = new SettingsWindow(settings) { Height = 2100 };
        var circle = new BarWindow(settings);
        circle.SetVoice(true);
        circle.SetStatus(new AgentStatus(AgentPhase.Acting, "Clicking"));
        var day = Save(bar, "day");
        var circleByDay = Save(circle, "day-circle");
        Skin.Apply(Appearance.Dark);
        var night = Save(bar, "night");
        Assert.True(Brightness(day) > 180);
        Assert.InRange(Brightness(night), 30, 90);
        var circleByNight = Save(circle, "night-circle");
        bar.SetStatus(new AgentStatus(AgentPhase.Confirming, "Needs your OK"));
        bar.ShowQuestion("Send \"Running 10 minutes late, sorry!\" to Priya Shah?");
        var question = Save(bar, "night-confirm");
        Save(open, "settings-night");
        open.Height = 760;
        Save(open, "settings-night-top");
        WriteAnswers(settings, "-night");
        var captions = new CaptionWindow(settings, () => Rect.Empty);
        const string Words = "I found three flights. The cheapest is $412 on TAP, leaving at 10:40 with one stop in Porto.";
        SaveScene(circleByNight, Caption(captions, Words, "caption"), "scene-night");
        SaveScene(question, Caption(captions, "The reply to Priya is ready.", "caption-short"), "scene-night-confirm");
        Skin.Apply(Appearance.Light);

        SaveCursor();
        SaveScene(circleByDay, Caption(captions, Words, "caption"));
        SaveScene(day, Caption(captions, Words, "caption"), "scene-typing");
        SaveScene(label, null, "scene-dimmest", EdgeGlow.Dimmest);
        CutCaptions();
        PlaceBar();
        ListOllama();
        // These show windows, which could take focus from whatever somebody is doing.
        if (Environment.GetEnvironmentVariable("CI") is not null)
        {
            SwitchModes();
            ShowCaptions();
            ShowAnswers();
        }
        FilmWeather();
    }

    private static BitmapSource Caption(CaptionWindow window, string text, string name)
    {
        window.SetWords(text);
        window.Box.Opacity = 1;
        var picture = Save(window, name);
        // The box has to fit these words, not the ones before them.
        var words = new TextBlock { Text = text, Style = window.Words.Style, FontSize = window.Words.FontSize, LineHeight = window.Words.LineHeight, FontWeight = window.Words.FontWeight };
        words.Measure(new Size(window.Box.MaxWidth - window.Box.Padding.Left - window.Box.Padding.Right, 1000));
        Assert.Equal(words.DesiredSize.Width, window.Words.ActualWidth, 1.5);
        Assert.Equal(words.DesiredSize.Height, window.Words.ActualHeight, 1.5);
        return picture;
    }

    private const string LongAnswer = """
        I found three flights to Lisbon on March 14. **TAP is the cheapest**, and the only one that lands before dark.

        ## Flights
        1. **TAP 204**: $412, leaves 10:40, one stop in Porto
        2. **United 64**: $538, leaves 17:15, nonstop
           - Checked bag included
        3. **Iberia 6250**: $561, leaves 18:05, one stop in Madrid

        ## What to know
        - Prices are for one adult with *hand luggage only*.
        - The booking page is at [TAP](https://www.flytap.com/en-us/).

        ```
        LIS  Humberto Delgado Airport
        ```
        """;

    private static void WriteAnswers(AppSettings settings, string suffix = "")
    {
        var window = new AnswerWindow(settings);
        window.SetAnswer("Your alarm is set for 7:00 tomorrow.");
        window.Height = window.MinHeight;
        Save(window, "answer-short" + suffix);
        window.SetAnswer(LongAnswer);
        window.Height = 640;
        Save(window, "answer" + suffix);
        var text = new System.Windows.Documents.TextRange(window.Answer.Document.ContentStart, window.Answer.Document.ContentEnd).Text;
        Assert.Contains("TAP is the cheapest, and", text);
        Assert.Contains("TAP (https://www.flytap.com/en-us/).", text);
        Assert.DoesNotContain("*", text);
        Assert.DoesNotContain("#", text);
        // The buttons stay in the window, however long it is.
        window.SetAnswer(string.Join("\n\n", Enumerable.Repeat(LongAnswer, 10)));
        window.Height = 480;
        Save(window, "answer-scrolls" + suffix);
        var content = (FrameworkElement)window.Content;
        var button = window.CloseButton.TransformToAncestor(content).TransformBounds(new Rect(window.CloseButton.RenderSize));
        Assert.True(new Rect(0, 0, window.Width, window.Height).Contains(button));
        Assert.True(window.Answer.ExtentHeight > window.Answer.ViewportHeight + 1000);
    }

    /// <summary>It opens as tall as it needs to be, in view, without taking the keyboard, and isn't kept in front.</summary>
    private static void ShowAnswers()
    {
        var area = SystemParameters.WorkArea;
        double Open(string text)
        {
            var window = new AnswerWindow(new AppSettings());
            window.Present(text, focus: false);
            Wait(100);
            Assert.True(window.IsVisible && !window.IsActive && !window.Topmost);
            Assert.InRange(window.ActualHeight, window.MinHeight, area.Height * 0.76);
            Assert.InRange(window.Left, area.Left, area.Right - window.ActualWidth);
            Assert.InRange(window.Top, area.Top, area.Bottom - window.ActualHeight);
            var tall = window.ActualHeight;
            // It can be read again while it's still open.
            window.Present("Another answer.", focus: false);
            Assert.Equal(tall, window.ActualHeight, 1.0);
            window.Close();
            return tall;
        }
        Assert.True(Open("Done.") < Open(LongAnswer));
        Open(string.Join("\n\n", Enumerable.Repeat(LongAnswer, 10)));
    }

    private static void CutCaptions()
    {
        Assert.Empty(CaptionWindow.Pages(" \n "));
        Assert.Equal(["Done. I sent it to Priya."], CaptionWindow.Pages("**Done.**\nI sent it  to `Priya`."));
        // Dots inside names and prices aren't the end of a sentence.
        Assert.Equal(["Open cloudive.exe v0.3.0 for $4.50"], CaptionWindow.Pages("Open cloudive.exe v0.3.0 for $4.50"));
        foreach (var text in new[]
        {
            string.Join(" ", Enumerable.Repeat("A sentence of about fifty letters, more or less so.", 12)),
            string.Join(" ", Enumerable.Repeat("word", 200)) + ".", new string('x', 1000), new string('y', 171), "Short. " + new string('z', 400),
        })
        {
            var pages = CaptionWindow.Pages(text);
            Assert.All(pages, page => Assert.InRange(page.Length, 1, CaptionWindow.PageLength));
            Assert.Equal(text.Replace(" ", ""), string.Concat(pages).Replace(" ", ""));
        }

        // The longest piece, in the widest letters, still has to fit in its window.
        var window = new CaptionWindow(new AppSettings(), () => Rect.Empty);
        Caption(window, string.Join(" ", Enumerable.Repeat("WWWWWWWW", 19)), "caption-widest");
        Assert.InRange(window.Box.ActualHeight, 100, window.Height - 20);

        // It keeps clear of a bar at the bottom, and doesn't move for one that isn't in the way.
        Assert.Equal(1000, CaptionWindow.Above(1000, 80, 500, 860, Rect.Empty));
        Assert.Equal(1000, CaptionWindow.Above(1000, 80, 500, 860, new Rect(770, 10, 380, 46)));
        Assert.Equal(1000, CaptionWindow.Above(1000, 80, 500, 860, new Rect(10, 980, 380, 46)));
        Assert.Equal(960, CaptionWindow.Above(1000, 80, 500, 860, new Rect(770, 960, 380, 46)));
    }

    private static void PlaceBar()
    {
        var area = SystemParameters.WorkArea;
        foreach (var size in new[] { 80, 100, 125, 150 })
            foreach (var place in Enum.GetValues<BarPlace>())
                foreach (var talking in new[] { false, true })
                {
                    var bar = new BarWindow(new AppSettings { BarPlace = place, BarSize = size });
                    bar.SetVoice(talking);
                    var name = $"place-{place}-{size}{(talking ? "-talk" : "")}";
                    Save(bar, name);
                    var small = OnScreen(bar, bar.Row);
                    bar.SetStatus(new AgentStatus(AgentPhase.Confirming, "Needs your OK"));
                    bar.ShowQuestion(string.Join(" ", Enumerable.Repeat("A long question that goes on for quite a while.", 30)));
                    Save(bar, name + "-card");
                    // All of it has to be on the screen, with the card open as far as it goes.
                    var whole = OnScreen(bar, bar.Shell);
                    Assert.True(area.Contains(whole), $"{name} is at {whole}, outside {area}.");
                    // It's in its own corner or middle, and the edges next to that don't move as it changes shape.
                    var row = OnScreen(bar, bar.Row);
                    Assert.Equal(place, BarWindow.Nearest(area, new Point(small.Left + small.Width / 2, small.Top + small.Height / 2)));
                    if (place.ToString().EndsWith("Left")) Assert.Equal(small.Left, row.Left, 0.6);
                    else if (place.ToString().EndsWith("Right")) Assert.Equal(small.Right, row.Right, 0.6);
                    else Assert.Equal(area.Left + area.Width / 2, row.Left + row.Width / 2, 0.6);
                    if (place.ToString().StartsWith("Top")) Assert.Equal(small.Top, whole.Top, 0.6);
                    else Assert.Equal(small.Bottom, whole.Bottom, 0.6);
                }

        // Dropped somewhere, it has to stay there.
        foreach (var (place, x, y) in new[] { (BarPlace.TopLeft, 200.0, 120.0), (BarPlace.TopRight, 900, 60), (BarPlace.BottomMiddle, 600, 640), (BarPlace.TopMiddle, 640, 0) })
        {
            var bar = new BarWindow(new AppSettings { BarPlace = place, BarX = area.Left + x, BarY = area.Top + y });
            bar.SetVoice(true);
            Save(bar, "place-dragged");
            var row = OnScreen(bar, bar.Row);
            Assert.Equal(area.Left + x, place == BarPlace.TopLeft ? row.Left : place == BarPlace.TopRight ? row.Right : row.Left + row.Width / 2, 1.0);
            Assert.Equal(area.Top + y, place == BarPlace.BottomMiddle ? row.Bottom : row.Top, 1.0);
        }
        // Dragged somewhere that's gone since, such as another monitor, it comes back into view.
        var lost = new BarWindow(new AppSettings { BarPlace = BarPlace.BottomRight, BarX = 99999, BarY = 99999 });
        Save(lost, "place-lost");
        var everywhere = new Rect(SystemParameters.VirtualScreenLeft - 1, SystemParameters.VirtualScreenTop - 1, SystemParameters.VirtualScreenWidth + 2, SystemParameters.VirtualScreenHeight + 2);
        Assert.True(everywhere.Contains(OnScreen(lost, lost.Shell)));
    }

    private static Rect OnScreen(BarWindow bar, FrameworkElement element)
    {
        var at = element.TransformToAncestor((Visual)bar.Content).TransformBounds(new Rect(element.RenderSize));
        var zoom = bar.Zoom.ScaleX;
        return new Rect(bar.Left + at.X * zoom, bar.Top + at.Y * zoom, at.Width * zoom, at.Height * zoom);
    }

    private static void ListOllama()
    {
        // The app has this while it runs. Without it, replies would arrive on the wrong thread.
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        const string Tags = """{"models":[{"name":"gemma4:12b"},{"name":"llama3.2:3b"},{"name":"qwen3-vl:8b"}]}""";
        const string Good = """{"capabilities":["completion","vision","tools"]}""";
        const string Blind = """{"capabilities":["completion","tools"]}""";
        // The first model is offered in place of one that isn't there, but one that is there is kept.
        foreach (var (saved, expected) in new[] { ("qwen3-vl", "gemma4:12b"), ("qwen3-vl:8b", "qwen3-vl:8b"), ("llama3.2:3b", "llama3.2:3b") })
        {
            using var server = new FakeServer(Tags, Good, Blind, Good);
            var settings = new AppSettings { ActiveProvider = "ollama" };
            (settings.Provider.BaseUrl, settings.Provider.Model) = (server.Url + "/v1", saved);
            var window = new SettingsWindow(settings) { Height = 900 };
            Assert.False(window.LoadButton.IsEnabled);
            for (var i = 0; i < 100 && !window.LoadButton.IsEnabled; i++) Wait(50);
            Assert.Equal(["gemma4:12b", "qwen3-vl:8b"], window.Model.ItemsSource.Cast<string>());
            Assert.Equal(expected, window.Model.Text);
            Assert.Contains("Left out, because they can't: llama3.2:3b.", window.ModelNote.Text);
            Save(window, "settings-ollama");
        }
    }

    /// <summary>The two shortcuts. The window has to be shown for this.</summary>
    private static void SwitchModes()
    {
        var bar = new BarWindow(new AppSettings());
        var voice = new List<bool>();
        bar.VoiceChanged += voice.Add;
        void Press(bool talk, bool visible, params bool[] expected)
        {
            voice.Clear();
            bar.Toggle(talk);
            Wait(30);
            Assert.Equal(visible, bar.IsVisible);
            Assert.Equal(expected, voice);
        }
        Press(talk: true, visible: true, true);
        // Turning out not to have a microphone mustn't stop the shortcut from hiding it.
        bar.SetVoice(false);
        Press(talk: true, visible: false, false);
        Press(talk: false, visible: true);
        Press(talk: true, visible: true, true);
        Press(talk: false, visible: true, false);
        Press(talk: false, visible: false);
        Press(talk: true, visible: true, true);
        voice.Clear();
        bar.Dismiss();
        Assert.Equal([false], voice);
        bar.Close();
    }

    /// <summary>The captions' comings and goings. Nothing here takes focus or gets in the way of the mouse.</summary>
    private static void ShowCaptions()
    {
        var captions = new CaptionWindow(new AppSettings(), () => Rect.Empty);
        captions.Hold("Downloading. 1%");
        captions.Hold("Downloading. 2%");
        Wait(30);
        Assert.True(captions.IsVisible && !captions.IsActive);
        Assert.Equal("Downloading. 2%", captions.Words.Text);
        captions.Release();
        Assert.False(captions.IsVisible);
        captions.Say("Hi.");
        // Only what was being held is let go.
        captions.Release();
        Assert.True(captions.IsVisible);
        var time = CaptionWindow.TimeToRead("Hi.", last: true);
        Wait((int)time.TotalMilliseconds - 700);
        Assert.True(captions.IsVisible);
        Wait(1400);
        Assert.False(captions.IsVisible);
        captions.Close();
    }

    /// <summary>Lets the icon's animations really run, still without showing anything. Each change of weather has to end up looking different.</summary>
    private static void FilmWeather()
    {
        Motion.Enabled = true;
        var bar = new BarWindow(new AppSettings());
        bar.SetVoice(true);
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

    /// <summary>How light the bar is, from 0 to 255.</summary>
    private static double Brightness(BitmapSource bar)
    {
        var pixels = new byte[4];
        bar.CopyPixels(new Int32Rect(bar.PixelWidth / 2 + 60, 2 * 58, 1, 1), pixels, 4, 0);
        return (pixels[0] + pixels[1] + pixels[2]) / 3.0;
    }

    /// <summary>The buttons are at the bottom of the card, so a card that is too short hides them.</summary>
    private static void AssertCardFits(BarWindow bar, FrameworkElement button)
    {
        Assert.True(button.IsArrangeValid && button.ActualHeight > 0);
        Assert.Equal(bar.CardBody.ActualHeight, bar.Card.ActualHeight, 1.0);
        Assert.Equal(BarWindow.TypingWidth, bar.Shell.ActualWidth);
    }

    /// <summary>The words and buttons next to the circle mustn't be cut short or on top of each other.</summary>
    private static void AssertRowFits(BarWindow bar)
    {
        Rect At(FrameworkElement e) => e.TransformToAncestor(bar.Row).TransformBounds(new Rect(e.RenderSize));
        Assert.Equal(BarWindow.Circle, bar.Row.ActualHeight);
        Assert.InRange(At(bar.Buttons).Right, 0, bar.Row.ActualWidth);
        if (bar.StatusText.Visibility != Visibility.Visible) return;
        var words = new TextBlock { Text = bar.StatusText.Text, Style = bar.StatusText.Style, FontWeight = bar.StatusText.FontWeight, TextWrapping = TextWrapping.NoWrap };
        words.Measure(new Size(1000, 100));
        Assert.True(bar.StatusText.ActualWidth >= words.DesiredSize.Width - 1, $"\"{words.Text}\" is cut short.");
        Assert.True(bar.Buttons.ActualWidth == 0 || At(bar.StatusText).Right <= At(bar.Buttons).Left);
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
    private static void SaveScene(BitmapSource bar, BitmapSource? caption, string name = "scene", double glow = 1)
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
        Add(new Image { Source = bar }, 960 - bar.Width / 2, -10, bar.Width, bar.Height);
        if (caption is not null) Add(new Image { Source = caption }, 960 - caption.Width / 2, 992 - caption.Height, caption.Width, caption.Height);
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
