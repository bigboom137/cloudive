using Cloudive.Agent;
using Cloudive.Voice;

namespace Cloudive.UI;

/// <summary>
/// The answer at the end of a task, in an ordinary window that stays until it's closed. What the AI says along the way
/// goes in <see cref="CaptionWindow"/> instead.
/// </summary>
internal sealed class AnswerWindow
{
    // At the usual size.
    private const int Wide = 640, Least = 260, Around = 130;
    private const double TextSize = 16;
    /// <summary>How much of the screen's height a long answer may open to. After that, it scrolls.</summary>
    private const double Tallest = 0.7;

    private readonly AppSettings _settings;
    private readonly Reader _reader;
    private readonly Gtk.Box _answer = Ui.Column(0).Class("answer");
    private readonly Gtk.ScrolledWindow _scroll;
    private readonly Gtk.Button _copy, _listen;
    private string _text = "";

    public Gtk.Window Window { get; }
    public event Action? ReplyClicked;

    /// <param name="screen">How tall the monitor is that the person is using.</param>
    /// <param name="reader">What reads the answer out loud.</param>
    public AnswerWindow(AppSettings settings, Reader reader, string text, int screen)
    {
        (_settings, _reader) = (settings, reader);
        _copy = Ui.Button("Copy", () => { Ui.Copy(_copy!, AnswerText.Plain(_text)); _copy!.SetLabel("Copied"); });
        _listen = Ui.Button("Listen", OnListen);
        var close = Ui.Button("Close", () => Window!.Close(), "primary");
        foreach (var button in new[] { _copy, _listen, close }) button.SetSizeRequest(88, -1);
        var foot = Ui.Row(8, _copy, _listen, Gtk.Label.New("").Place(wide: true), Ui.Button("Reply", () => ReplyClicked?.Invoke()), close).Class("foot");
        _scroll = OwnWindow.Scroll(_answer.Place(start: 26, end: 26, top: 16, bottom: 18));

        SetAnswer(text);
        var wide = (int)(Wide * settings.BarSize / 100.0);
        _answer.Measure(Gtk.Orientation.Vertical, wide - 52, out _, out var tall, out _, out _);
        Window = OwnWindow.New("Cloudive's answer", "Answer", wide, (int)Math.Clamp(tall + 34 + Around, Least, screen * Tallest), 64, Ui.Column(0, _scroll, foot));
        reader.Changed += ShowReading;
        Skin.Changed += Write;
        // A screen reader only hears about what's on the screen.
        Window.OnMap += (_, _) => new Timer(() => _copy.Tell(AnswerText.Plain(_text))).Start(300);
        Window.OnCloseRequest += (_, _) =>
        {
            reader.Changed -= ShowReading;
            Skin.Changed -= Write;
            reader.Stop();
            return false;
        };
    }

    public void SetAnswer(string text)
    {
        // It may be reading the one before.
        _reader.Stop();
        _text = text;
        _copy.SetLabel("Copy");
        Write();
        _scroll.GetVadjustment().SetValue(0);
        if (_copy.GetMapped()) _copy.Tell(AnswerText.Plain(text));
    }

    private void Write()
    {
        _answer.Clear();
        WrittenAnswer.Add(_answer, _text, TextSize * _settings.BarSize / 100.0, Browser.Open);
    }

    private void ShowReading() => _listen.SetLabel(_reader.Saying is null ? "Listen" : "Stop");

    private void OnListen()
    {
        if (_reader.Saying is not null) _reader.Stop();
        else _ = _reader.ReadAsync(_text);
    }
}
