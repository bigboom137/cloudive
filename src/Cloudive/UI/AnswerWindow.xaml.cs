using System.Windows;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.UI;

/// <summary>
/// The answer at the end of a task, in an ordinary window that stays until it's closed. What the AI says along the way
/// goes in <see cref="CaptionWindow"/> instead.
/// </summary>
public partial class AnswerWindow : Window
{
    // At the usual size.
    private const double Wide = 640, TextSize = 16;
    /// <summary>How much of the screen's height a long answer may open to. After that, it scrolls.</summary>
    private const double Tallest = 0.75;

    private readonly AppSettings _settings;
    private string _text = "";

    public event Action? ReplyClicked;

    public AnswerWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        SourceInitialized += (_, _) => ColorTitleBar();
        Skin.Changed += ColorTitleBar;
        Closed += (_, _) => Skin.Changed -= ColorTitleBar;
    }

    private void ColorTitleBar() =>
        Win32.SetTitleBarColor(new WindowInteropHelper(this).Handle, ((SolidColorBrush)FindResource("SkyTop")).Color);

    /// <summary>Opens in the middle of the monitor the person is using, as tall as the answer needs.</summary>
    /// <param name="focus">Whether to take the keyboard, or leave it to whatever they're using.</param>
    public void Present(string text, bool focus)
    {
        SetAnswer(text);
        var size = _settings.BarSize / 100.0;
        if (!IsVisible)
        {
            var handle = new WindowInteropHelper(this).EnsureHandle();
            var at = Win32.CursorPosition();
            var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(at.X, at.Y)).WorkingArea;
            // Move onto that monitor first, because the size in real pixels depends on its scaling.
            Win32.SetWindowPos(handle, 0, area.X, area.Y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Width = Math.Min(Wide * size, area.Width / dpi * 0.94);
            MaxHeight = area.Height / dpi * Tallest;
            SizeToContent = SizeToContent.Height;
            Show();
            UpdateLayout();
            var tall = ActualHeight;
            // From here on, the person can make it any size.
            SizeToContent = SizeToContent.Manual;
            (Height, MaxHeight) = (tall, double.PositiveInfinity);
            Win32.SetWindowPos(handle, 0, (int)(area.X + (area.Width - ActualWidth * dpi) / 2), (int)(area.Y + (area.Height - tall * dpi) / 2), 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        }
        else if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Raise();
        if (!focus) return;
        Activate();
        Answer.Focus();
    }

    /// <summary>Puts it in front of the other windows once. After that, it's covered like any other when the person moves on.</summary>
    private void Raise()
    {
        var handle = new WindowInteropHelper(this).Handle;
        foreach (var after in new nint[] { -1, -2 })
            Win32.SetWindowPos(handle, after, 0, 0, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOMOVE | Win32.SWP_NOACTIVATE);
    }

    internal void SetAnswer(string text)
    {
        _text = text;
        CopyButton.Content = "Copy";
        Answer.Document = Write(text, TextSize * _settings.BarSize / 100.0);
        Answer.ScrollToHome();
    }

    private static FlowDocument Write(string text, double size)
    {
        var document = new FlowDocument { PagePadding = new Thickness(6, 0, 6, 0), FontSize = size, LineHeight = size * 1.5, TextAlignment = TextAlignment.Left };
        AnswerBlock? last = null;
        foreach (var block in AnswerText.Read(text))
        {
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            foreach (var words in block.Words) paragraph.Inlines.Add(Write(words, inCode: block.Kind == BlockKind.Code));
            var gap = last is null ? 0 : block.Kind == BlockKind.Heading ? size : block.Kind == BlockKind.Item && last.Kind == BlockKind.Item ? size * 0.25 : last.Kind == BlockKind.Heading ? size * 0.35 : size * 0.7;
            last = block;
            if (block.Kind == BlockKind.Item)
            {
                var number = int.TryParse(block.Marker.TrimEnd('.', ')'), out var n) ? n : 0;
                document.Blocks.Add(new List(new ListItem(paragraph))
                {
                    MarkerStyle = number > 0 ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    StartIndex = Math.Max(1, number),
                    Margin = new Thickness(block.Level * size * 1.4, gap, 0, 0),
                    Padding = new Thickness(size * 1.6, 0, 0, 0),
                });
                continue;
            }
            paragraph.Margin = new Thickness(0, gap, 0, 0);
            if (block.Kind == BlockKind.Heading) (paragraph.FontSize, paragraph.LineHeight, paragraph.FontWeight) = (size * 1.2, size * 1.6, FontWeights.SemiBold);
            if (block.Kind == BlockKind.Code)
            {
                paragraph.Padding = new Thickness(size * 0.8, size * 0.5, size * 0.8, size * 0.5);
                paragraph.SetResourceReference(TextElement.BackgroundProperty, "Haze");
            }
            document.Blocks.Add(paragraph);
        }
        return document;
    }

    private static Run Write(AnswerWords words, bool inCode)
    {
        var run = new Run(words.Text);
        if (words.Bold) run.FontWeight = FontWeights.SemiBold;
        if (words.Italic) run.FontStyle = FontStyles.Italic;
        if (!words.Code) return run;
        run.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        if (!inCode) run.SetResourceReference(TextElement.BackgroundProperty, "Haze");
        return run;
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(AnswerText.Plain(_text));
            CopyButton.Content = "Copied";
        }
        // Another app can be holding on to the clipboard.
        catch (System.Runtime.InteropServices.ExternalException) { CopyButton.Content = "Try again"; }
    }

    private void OnReply(object sender, RoutedEventArgs e) => ReplyClicked?.Invoke();
    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
