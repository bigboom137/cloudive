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

    public static Color Paint(this Context context, int color) => new(context.GetColor(color));

    public static GradientDrawable Rounded(this Context context, int color, double radius, int? line = null, double lineWidth = 1)
    {
        var shape = new GradientDrawable();
        shape.SetColor(context.Paint(color));
        shape.SetCornerRadius(context.Dp(radius));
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
        button.Background = context.Pressable(context.Rounded(primary ? Resource.Color.sky : Resource.Color.haze, 22), 22);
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
        button.Background = context.Pressable(context.Rounded(back == 0 ? Resource.Color.surface : back, 22), 22);
        button.SetPadding(context.Dp(9), context.Dp(9), context.Dp(9), context.Dp(9));
        button.SetScaleType(ImageView.ScaleType.FitCenter);
        button.LayoutParameters = new LinearLayout.LayoutParams(context.Dp(42), context.Dp(42)) { Gravity = GravityFlags.CenterVertical };
        button.Click += (_, _) => clicked();
        return button.Yields(0.86f);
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
