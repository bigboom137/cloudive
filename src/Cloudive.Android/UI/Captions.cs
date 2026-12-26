using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>
/// What Cloudive says in Live, to read along with. All of it is there from the start, so that no word has to move, but
/// only gets its full color as it's said. It shows a few lines at a time, and keeps up with the voice.
/// </summary>
internal sealed class Captions : ScrollView
{
    private const int Lines = 3;
    private readonly TextView _words;
    private readonly Faint _faint = new();
    private string _text = "";
    private bool _aloud, _few;
    private int _said, _line;

    public Captions(Context context) : base(context)
    {
        Focusable = false;
        VerticalScrollBarEnabled = false;
        // Says that there's more above or below.
        VerticalFadingEdgeEnabled = true;
        SetFadingEdgeLength(context.Dp(16));
        _words = context.Words("", context.Reads(18));
        _words.Gravity = GravityFlags.CenterHorizontal;
        AddView(_words, new LayoutParams(LayoutParams.MatchParent, LayoutParams.WrapContent));
    }

    /// <summary>Whether there's anything to read.</summary>
    public bool Any => _text.Length > 0;

    /// <param name="aloud">Whether it's being said, and <see cref="Follow"/> tells how far that is. Otherwise all of it is there to be read.</param>
    public void Show(string text, bool aloud)
    {
        if (_text == text && _aloud == aloud) return;
        var same = _text == text;
        (_text, _aloud) = (text, aloud);
        if (same && !aloud)
        {
            // It has finished, or was interrupted, and what's left can still be read.
            (_words.TextFormatted as ISpannable)?.RemoveSpan(_faint);
            return;
        }
        (_said, _line, _few) = (0, 0, aloud);
        ScrollTo(0, 0);
        RequestLayout();
        if (!aloud || text.Length == 0)
        {
            _words.Text = text;
            _words.Reveal();
            return;
        }
        var words = new SpannableString(text);
        words.SetSpan(_faint, 0, text.Length, SpanTypes.ExclusiveExclusive);
        _words.SetText(words, TextView.BufferType.Spannable);
    }

    /// <summary>The voice has got to here.</summary>
    /// <param name="end">Where the word it's saying ends.</param>
    public void Follow(int end)
    {
        end = Math.Min(end, _text.Length);
        if (!_aloud || end <= _said || _words.TextFormatted is not ISpannable words) return;
        _said = end;
        words.RemoveSpan(_faint);
        if (end < _text.Length) words.SetSpan(_faint, end, _text.Length, SpanTypes.ExclusiveExclusive);
        KeepUp();
    }

    /// <summary>Keeps the line that's being said in the middle, with the one before it and the one to come.</summary>
    private void KeepUp()
    {
        if (_words.Layout is not { } layout || _said == 0) return;
        var line = layout.GetLineForOffset(_said - 1);
        if (line == _line) return;
        _line = line;
        var top = layout.GetLineTop(Math.Max(0, line - 1));
        if (Motion.On) SmoothScrollTo(0, top);
        else ScrollTo(0, top);
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        // Turned sideways, what's above and below it takes up much of the screen.
        var screen = Context!.Resources!.DisplayMetrics!.HeightPixels;
        var most = Math.Max(Context!.Dp(72), Math.Min(_few ? _words.LineHeight * Lines + Context!.Dp(2) : (int)(screen * 0.26), screen - Context!.Dp(215)));
        base.OnMeasure(widthMeasureSpec, MeasureSpec.MakeMeasureSpec(most, MeasureSpecMode.AtMost));
    }

    protected override void OnLayout(bool changed, int left, int top, int right, int bottom)
    {
        base.OnLayout(changed, left, top, right, bottom);
        // Turned, or only now there, the words are on other lines.
        if (!changed || !_aloud) return;
        _line = -1;
        KeepUp();
    }

    private sealed class Faint : CharacterStyle, IUpdateAppearance
    {
        public override void UpdateDrawState(TextPaint? paint) { if (paint is not null) paint.Alpha = (int)(paint.Alpha * 0.36f); }
    }
}

/// <summary>A few words with light running across them, for as long as something is going on.</summary>
internal sealed class Glimmer : TextView
{
    private readonly Color _quiet, _bright;
    private readonly Matrix _place = new();
    private LinearGradient? _light;
    private int _wide;

    public Glimmer(Context context) : base(context)
    {
        (_quiet, _bright) = (context.Paint(Resource.Color.text_quiet), context.Paint(Resource.Color.sky));
        SetTextSize(Android.Util.ComplexUnitType.Sp, 16);
        SetTextColor(context.Paint(Resource.Color.sky));
        SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal), TypefaceStyle.Normal);
        SetSingleLine(true);
        Ellipsize = TextUtils.TruncateAt.End;
        SetMaxWidth(context.Dp(210));
    }

    protected override void OnDraw(Canvas canvas)
    {
        if (Motion.On && Width > 0)
        {
            if (_light is null || _wide != Width)
            {
                _wide = Width;
                _light = new LinearGradient(0, 0, Width, 0, [_quiet.ToArgb(), _bright.ToArgb(), _bright.ToArgb(), _quiet.ToArgb()], [0, 0.4f, 0.6f, 1], Shader.TileMode.Clamp!);
            }
            var way = Android.OS.SystemClock.UptimeMillis() % 1500 / 1500f;
            _place.SetTranslate(Width * (2.2f * way - 1.1f), 0);
            _light.SetLocalMatrix(_place);
            Paint!.SetShader(_light);
            this.Again(60);
        }
        base.OnDraw(canvas);
    }
}
