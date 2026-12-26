using Android.Content;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

/// <summary>Something to press: a picture in a circle, with its name below.</summary>
internal sealed class Tile : LinearLayout
{
    private readonly ImageView _picture;
    private readonly TextView _name;

    /// <param name="lit">Whether it stands out from the others.</param>
    public Tile(Context context, string name, int icon, Action clicked, bool lit = false) : base(context)
    {
        Orientation = Orientation.Vertical;
        SetGravity(GravityFlags.CenterHorizontal);
        SetPadding(0, context.Dp(5), 0, context.Dp(5));
        (Clickable, Focusable) = (true, true);
        _picture = new ImageView(context);
        _picture.SetScaleType(ImageView.ScaleType.FitCenter);
        _picture.SetPadding(context.Dp(12), context.Dp(12), context.Dp(12), context.Dp(12));
        AddView(_picture, new LayoutParams(context.Dp(48), context.Dp(48)));
        _name = context.Words("", 12);
        _name.Gravity = GravityFlags.Center;
        _name.SetMaxLines(1);
        // Smaller rather than cut off, because there are always four next to each other.
        _name.SetAutoSizeTextTypeUniformWithConfiguration(8, 12, 1, (int)Android.Util.ComplexUnitType.Sp);
        AddView(_name, new LayoutParams(ViewGroup.LayoutParams.MatchParent, context.Dp(18 * Math.Clamp(context.Resources!.Configuration!.FontScale, 1, 1.6f))) { TopMargin = context.Dp(4) });
        Click += (_, _) => clicked();
        this.Yields(0.92f);
        Show(name, icon, lit);
    }

    public void Show(string name, int icon, bool lit)
    {
        _name.Text = name;
        ContentDescription = name;
        _picture.SetImageResource(icon);
        _picture.ImageTintList = Android.Content.Res.ColorStateList.ValueOf(Context!.Paint(lit ? Resource.Color.on_sky : Resource.Color.sky));
        _picture.Background = Context!.Pressable(Context!.Rounded(lit ? Resource.Color.sky : Resource.Color.haze, Look.Circle), Look.Circle);
    }
}

/// <summary>What there is to press in the panel, four next to each other, so that everything has a place of its own and nothing has to be scrolled to.</summary>
internal sealed class Options : LinearLayout
{
    private const int Across = 4;
    private int _count;

    public Options(Context context) : base(context) => Orientation = Orientation.Vertical;

    public Tile Add(string name, int icon, Action clicked, bool lit = false)
    {
        if (_count++ % Across == 0) AddView(new LinearLayout(Context!) { Orientation = Orientation.Horizontal }, Context!.Wide(top: _count > 1 ? 4 : 0));
        var tile = new Tile(Context!, name, icon, clicked, lit);
        ((LinearLayout)GetChildAt(ChildCount - 1)!).AddView(tile, new LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        return tile;
    }

    /// <summary>Whether it shows more than the first four.</summary>
    public bool Open { get; private set; }

    public void SetOpen(bool on)
    {
        var opens = on && !Open;
        Open = on;
        for (var i = 1; i < ChildCount; i++)
        {
            GetChildAt(i)!.Show(on);
            if (opens) GetChildAt(i)!.Arrive(40 * i, 10);
        }
    }
}
