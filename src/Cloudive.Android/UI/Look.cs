using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>Colors, sizes and the few controls Cloudive is made of. The colors come from resources, which follow the phone's dark theme.</summary>
internal static class Look
{
    public static int Dp(this Context context, double size) => (int)Math.Round(size * context.Resources!.DisplayMetrics!.Density);

    /// <summary>What the person wants it to look like, or did when this came up.</summary>
    private static Style Styled(this Context context) => context is IDressed dressed ? dressed.Style : Style.Now;

    /// <summary>One of Cloudive's own colors, in the family of colors the person chose.</summary>
    public static Color Paint(this Context context, int color) => context.Styled().Paint(context, color);

    /// <summary>The same for a color that isn't among those.</summary>
    public static Color Dye(this Context context, Color usual) => context.Styled().Dye(usual);

    /// <summary>How large to write what's asked and answered.</summary>
    public static float Reads(this Context context, float size) => size * context.Styled().Text / 100;

    /// <summary>How round a corner is, in pixels, given how round it usually is.</summary>
    public static int Corner(this Context context, double radius) => context.Dp(radius * context.Styled().Corners / 100);

    /// <summary>How large the ball of light is. Turned sideways, there has to be space left for the panel.</summary>
    public static int Ball(this Context context) => Math.Min(context.Dp(210 * context.Styled().Ball / 100.0), (int)(context.Resources!.DisplayMetrics!.HeightPixels * 0.42));

    /// <summary>What the ball of light does while somebody talks to it.</summary>
    public static BallMoves BallMoves(this Context context) => context.Styled().Moves;

    /// <summary>How round the panel is: about as much as the buttons along its lower edge, and the space around those.</summary>
    public const double PanelCorner = 40;
    /// <summary>Round at any setting, however large it is.</summary>
    public const double Circle = 1000;

    public static GradientDrawable Rounded(this Context context, int color, double radius, int? line = null, double lineWidth = 1)
    {
        var shape = new GradientDrawable();
        shape.SetColor(context.Paint(color));
        shape.SetCornerRadius(context.Corner(radius));
        if (line is { } border) shape.SetStroke(context.Dp(lineWidth), context.Paint(border));
        return shape;
    }

    public static RippleDrawable Pressable(this Context context, GradientDrawable shape, double radius) =>
        new(ColorStateList.ValueOf(context.Paint(Resource.Color.pressed)), shape, context.Rounded(Resource.Color.surface, radius));

    public static TextView Words(this Context context, string text, float size = 15, int color = 0, bool bold = false)
    {
        var view = new TextView(context) { Text = text };
        view.SetTextSize(Android.Util.ComplexUnitType.Sp, size);
        view.SetTextColor(context.Paint(color == 0 ? Resource.Color.text : color));
        view.SetLineSpacing(0, 1.12f);
        if (bold) view.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal), TypefaceStyle.Normal);
        return view;
    }

    public static Button Push(this Context context, string text, Action clicked, bool primary = false)
    {
        var button = new Button(context) { Text = text, StateListAnimator = null };
        button.SetAllCaps(false);
        button.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        button.SetTextColor(context.Paint(primary ? Resource.Color.on_sky : Resource.Color.text));
        button.Background = context.Pressable(context.Rounded(primary ? Resource.Color.sky : Resource.Color.haze, 26), 26);
        button.SetMinHeight(context.Dp(44));
        button.SetMinimumHeight(context.Dp(44));
        button.SetPadding(context.Dp(18), 0, context.Dp(18), 0);
        button.Click += (_, _) => clicked();
        return button.Yields();
    }

    /// <summary>A round button with a picture on it. The description is what screen readers say.</summary>
    public static ImageButton Round(this Context context, int icon, string description, Action clicked, int color = 0, int back = 0)
    {
        var button = new ImageButton(context) { ContentDescription = description };
        button.SetImageResource(icon);
        button.ImageTintList = ColorStateList.ValueOf(context.Paint(color == 0 ? Resource.Color.text : color));
        button.Background = context.Pressable(context.Rounded(back == 0 ? Resource.Color.surface : back, Circle), Circle);
        button.SetPadding(context.Dp(9), context.Dp(9), context.Dp(9), context.Dp(9));
        button.SetScaleType(ImageView.ScaleType.FitCenter);
        button.LayoutParameters = new LinearLayout.LayoutParams(context.Dp(42), context.Dp(42)) { Gravity = GravityFlags.CenterVertical };
        button.Click += (_, _) => clicked();
        return button.Yields(0.86f);
    }

    /// <summary>Has a round button show whether Cloudive asks first, as a shield, or goes ahead, as a red one that's crossed out.</summary>
    /// <param name="inset">How much of the space around it can be pressed as well.</param>
    public static void Guards(this ImageButton button, bool on, int back, double inset = 0)
    {
        var context = button.Context!;
        button.SetImageResource(on ? Resource.Drawable.ic_shield : Resource.Drawable.ic_shield_off);
        button.ImageTintList = ColorStateList.ValueOf(context.Paint(on ? Resource.Color.text : Resource.Color.coral));
        var shape = context.Pressable(context.Rounded(back, Circle, on ? null : Resource.Color.coral, 1.5), Circle);
        // A background with space around it takes that for the padding as well.
        var padding = button.PaddingLeft;
        button.Background = inset > 0 ? new InsetDrawable(shape, context.Dp(inset)) : shape;
        button.SetPadding(padding, padding, padding, padding);
        button.ContentDescription = on ? "Cloudive asks first. Turn on unrestricted mode, with your fingerprint or screen lock" : "Unrestricted mode is on. Turn it off";
        button.TooltipText = on ? "Asks first" : "Unrestricted";
    }

    /// <summary>Has the cursor and what's selected go with the rest.</summary>
    public static EditText Matching(this EditText field)
    {
        var sky = field.Context!.Paint(Resource.Color.sky);
        field.SetHighlightColor(Color.Argb(70, sky.R, sky.G, sky.B));
        foreach (var part in new[] { field.TextCursorDrawable, field.TextSelectHandle, field.TextSelectHandleLeft, field.TextSelectHandleRight }) part?.Mutate().SetTint(sky);
        return field;
    }

    /// <summary>
    /// Has a row that can get more than one line stay tidy: a picture in front of the words keeps to the first line, and the
    /// buttons to the last. With one line, they're all level.
    /// </summary>
    /// <param name="words">What there can be more lines of. All have to be the same size.</param>
    public static void Along(this LinearLayout row, params TextView[] words)
    {
        var (first, line) = (row.IndexOfChild(words[0]), words[0].LineHeight);
        View[] others = [.. Enumerable.Range(0, row.ChildCount).Select(at => row.GetChildAt(at)!).Where(child => child is not TextView)];
        // One line is as tall as the buttons, unless it's written very large.
        var tall = Math.Max(others.Max(other => other.LayoutParameters!.Height), line + row.Context!.Dp(12));
        var above = (tall - line) / 2;
        foreach (var text in words)
        {
            text.SetPadding(text.PaddingLeft, above, text.PaddingRight, above);
            text.SetMinimumHeight(tall);
            text.SetMinHeight(tall);
            text.Gravity = GravityFlags.CenterVertical | GravityFlags.Start;
        }
        foreach (var other in others)
        {
            var place = (LinearLayout.LayoutParams)other.LayoutParameters!;
            place.TopMargin = place.BottomMargin = (tall - place.Height) / 2;
            place.Gravity = other is not ImageButton && row.IndexOfChild(other) < first ? GravityFlags.Top : GravityFlags.Bottom;
        }
    }

    /// <summary>Lets the empty space around a round button be pressed as well, which makes it as large as Android recommends.</summary>
    public static ImageButton Roomy(this ImageButton button)
    {
        var context = button.Context!;
        var (size, padding) = (context.Dp(48), context.Dp(12));
        button.Background = new InsetDrawable(button.Background, context.Dp(3));
        button.SetPadding(padding, padding, padding, padding);
        (button.LayoutParameters!.Width, button.LayoutParameters.Height) = (size, size);
        return button;
    }

    public static void Show(this View view, bool on) => view.Visibility = on ? ViewStates.Visible : ViewStates.Gone;

    public static LinearLayout.LayoutParams Wide(this Context context, double top = 0, double bottom = 0) =>
        new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = context.Dp(top), BottomMargin = context.Dp(bottom) };
}
