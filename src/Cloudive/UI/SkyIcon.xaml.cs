using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Cloudive.UI;

public enum Weather { Calm, Windy, Racing, Sunny }

/// <summary>The bar's icon: a calm cloud, wind while the AI thinks, a racing cloud while it acts, and sun when it's the person's turn.</summary>
public partial class SkyIcon : UserControl
{
    // How long each line is that wind runs along.
    private const double Top = 68, Middle = 83, Bottom = 40, Streak = 31;

    private Weather _weather = Weather.Calm;

    public SkyIcon()
    {
        InitializeComponent();
        foreach (var (line, length) in new[] { (GustTop, Top), (GustMiddle, Middle), (GustBottom, Bottom), (TrailTop, Streak), (TrailBottom, Streak) })
        {
            // Dashes are measured in line widths. One dash, then a gap long enough to hide it past either end.
            var units = length / line.StrokeThickness;
            line.StrokeDashArray = [units * 0.55, units * 3];
            line.StrokeDashOffset = Hidden(units);
        }
    }

    public void Show(Weather weather)
    {
        if (_weather == weather) return;
        _weather = weather;
        var (windy, racing, sunny) = (weather == Weather.Windy, weather == Weather.Racing, weather == Weather.Sunny);

        Motion.To(Wind, OpacityProperty, windy ? 1 : 0, windy ? 320 : 180);
        Motion.To(WindShift, TranslateTransform.XProperty, windy ? 0 : -14, 380);
        // Without animation there are no gusts to see, so the shape itself has to be bold enough.
        WindShape.Opacity = Motion.Enabled ? 0.4 : 1;
        Blow(windy, (GustTop, Top, 0), (GustMiddle, Middle, 0.15), (GustBottom, Bottom, 0.3));

        // The wind carries the cloud off, and it drifts back in once the wind drops.
        Motion.To(Cloud, OpacityProperty, windy ? 0 : 1, windy ? 200 : 300);
        Motion.To(CloudShift, TranslateTransform.XProperty, windy ? 26 : racing ? 5 : sunny ? -3 : 0, 380);
        Scale(windy ? 0.7 : racing || sunny ? 0.88 : 1, 380);
        if (racing) Motion.Loop(CloudShift, TranslateTransform.YProperty, -7, -4, 520);
        else Motion.To(CloudShift, TranslateTransform.YProperty, sunny ? 5 : 0, 300);

        Motion.To(Trail, OpacityProperty, racing ? 1 : 0, 220);
        Blow(racing, (TrailTop, Streak, 0), (TrailBottom, Streak, 0.3));

        Motion.To(Sun, OpacityProperty, sunny ? 1 : 0, 260);
        Motion.To(SunShift, TranslateTransform.XProperty, sunny ? 0 : -8, 520, Motion.Settle);
        Motion.To(SunShift, TranslateTransform.YProperty, sunny ? 0 : 16, 520, Motion.Settle);
    }

    /// <summary>Swells the cloud while somebody is talking to it.</summary>
    public void Swell(bool on)
    {
        if (_weather == Weather.Calm) Scale(on ? 1.16 : 1, 180);
    }

    private void Scale(double value, int milliseconds)
    {
        Motion.To(CloudScale, ScaleTransform.ScaleXProperty, value, milliseconds);
        Motion.To(CloudScale, ScaleTransform.ScaleYProperty, value, milliseconds);
    }

    private static double Hidden(double units) => units * 0.55 + 1;

    private static void Blow(bool on, params (Path Line, double Length, double Delay)[] lines)
    {
        foreach (var (line, length, delay) in lines)
        {
            var units = length / line.StrokeThickness;
            if (on) Motion.Flow(line, Shape.StrokeDashOffsetProperty, Hidden(units), -units - 1, 1250, delay);
            else Motion.Set(line, Shape.StrokeDashOffsetProperty, Hidden(units));
        }
    }
}
