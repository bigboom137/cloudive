using System.Windows;
using System.Windows.Media;

namespace Cloudive.UI;

/// <summary>
/// The bar's background: a long, flat-bottomed cloud. The puffs rise above the element's own area, so whatever is
/// laid over it can treat it as a plain rounded box.
/// </summary>
public sealed class CloudShape : FrameworkElement
{
    /// <summary>How far the tallest puff rises above the top.</summary>
    public const double Rise = 30;
    private const double Corner = 30;

    // Where each puff is across the cloud, its radius and how far it rises.
    private static readonly (double At, double Radius, double Rise)[] Puffs =
        [(0.12, 30, 11), (0.205, 44, Rise), (0.30, 36, 18), (0.375, 30, 8), (0.735, 30, 9), (0.805, 38, 20), (0.88, 30, 9)];

    public static readonly DependencyProperty FillProperty = Drawn(nameof(Fill), typeof(Brush), null);
    public static readonly DependencyProperty StrokeProperty = Drawn(nameof(Stroke), typeof(Brush), null);
    public static readonly DependencyProperty StrokeThicknessProperty = Drawn(nameof(StrokeThickness), typeof(double), 1.0);
    /// <summary>0 for a flat top, 1 for full puffs.</summary>
    public static readonly DependencyProperty PuffinessProperty = Drawn(nameof(Puffiness), typeof(double), 1.0);

    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public double Puffiness { get => (double)GetValue(PuffinessProperty); set => SetValue(PuffinessProperty, value); }

    private static DependencyProperty Drawn(string name, Type type, object? value) =>
        DependencyProperty.Register(name, type, typeof(CloudShape), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext draw)
    {
        if (ActualWidth < Corner * 2 || ActualHeight < 1) return;
        var corner = Math.Min(Corner, ActualHeight / 2);
        Geometry outline = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), corner, corner);
        foreach (var (at, radius, rise) in Puffs)
        {
            // Never reaching below the bottom keeps it flat however short the bar is.
            var r = Math.Min(radius, (ActualHeight + rise) / 2);
            outline = Geometry.Combine(outline, new EllipseGeometry(new Point(at * ActualWidth, r - rise * Puffiness), r, r), GeometryCombineMode.Union, null);
        }
        draw.DrawGeometry(Fill, Stroke is null ? null : new Pen(Stroke, StrokeThickness) { LineJoin = PenLineJoin.Round }, outline);
    }
}
