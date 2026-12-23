using Android.Animation;
using Android.Content;
using Android.Views;
using Android.Widget;

namespace Cloudive.UI;

internal enum Weather { Calm, Windy, Racing, Sunny }

/// <summary>The same icon as on Windows: wind while the AI thinks, a racing cloud while it acts, and the sun when it's the person's turn.</summary>
internal sealed class SkyIcon : FrameLayout
{
    private readonly ImageView _sun, _trail, _cloud, _wind;
    private Weather? _weather;
    private ObjectAnimator? _motion;

    public SkyIcon(Context context) : base(context)
    {
        ImageView Layer(int picture)
        {
            var view = new ImageView(context) { Alpha = 0 };
            view.SetImageResource(picture);
            AddView(view, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            return view;
        }
        (_sun, _trail, _cloud, _wind) = (Layer(Resource.Drawable.sky_sun), Layer(Resource.Drawable.sky_trail), Layer(Resource.Drawable.sky_cloud), Layer(Resource.Drawable.sky_wind));
        Show(Weather.Calm);
    }

    public void Show(Weather weather)
    {
        if (_weather == weather) return;
        _weather = weather;
        void Fade(View view, bool on) => view.Animate()!.Alpha(on ? 1 : 0)!.SetDuration(200)!.Start();
        Fade(_wind, weather == Weather.Windy);
        Fade(_cloud, weather != Weather.Windy);
        Fade(_trail, weather == Weather.Racing);
        Fade(_sun, weather == Weather.Sunny);
        // The trail runs under the cloud, so the cloud makes room for it.
        _cloud.Animate()!.TranslationY(weather == Weather.Racing ? -Context!.Dp(5) : 0)!.SetDuration(200)!.Start();

        _motion?.Cancel();
        (_wind.TranslationX, _trail.TranslationX) = (0, 0);
        var moving = weather switch { Weather.Windy => _wind, Weather.Racing => _trail, _ => null };
        if (moving is null) return;
        var reach = Context!.Dp(weather == Weather.Racing ? 4 : 2.5);
        _motion = ObjectAnimator.OfFloat(moving, "translationX", -reach, reach)!;
        _motion.SetDuration(weather == Weather.Racing ? 260 : 700);
        _motion.RepeatMode = ValueAnimatorRepeatMode.Reverse;
        _motion.RepeatCount = ValueAnimator.Infinite;
        _motion.Start();
    }

    protected override void OnDetachedFromWindow()
    {
        _motion?.Cancel();
        base.OnDetachedFromWindow();
    }
}
