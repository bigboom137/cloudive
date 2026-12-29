namespace Cloudive.UI;

internal enum Icon { Microphone, Keyboard, More, Send, Stop, Close, Copy, Delete, Search, Back, Next }

/// <summary>Icons drawn from lines, in the color of the words around them. What icons a desktop has differs too much to count on.</summary>
internal static class Icons
{
    // All on a square of 16 by 16. The first is drawn as lines and the second filled in.
    private static (string Lines, string Solid) Shape(Icon icon) => icon switch
    {
        Icon.Microphone => ("M8 1.8 A2.2 2.2 0 0 1 10.2 4 V7.6 A2.2 2.2 0 0 1 5.8 7.6 V4 A2.2 2.2 0 0 1 8 1.8 Z M3.4 7.4 A4.6 4.6 0 0 0 12.6 7.4 M8 12 V14.4 M5.6 14.4 H10.4", ""),
        Icon.Keyboard => ("M2.6 3.8 H13.4 A1.4 1.4 0 0 1 14.8 5.2 V10.8 A1.4 1.4 0 0 1 13.4 12.2 H2.6 A1.4 1.4 0 0 1 1.2 10.8 V5.2 A1.4 1.4 0 0 1 2.6 3.8 Z M4 6.6 H4.1 M6.6 6.6 H6.7 M9.3 6.6 H9.4 M11.9 6.6 H12 M5.2 9.6 H10.8", ""),
        Icon.More => ("", "M2 8 A1.4 1.4 0 0 1 4.8 8 A1.4 1.4 0 0 1 2 8 Z M6.6 8 A1.4 1.4 0 0 1 9.4 8 A1.4 1.4 0 0 1 6.6 8 Z M11.2 8 A1.4 1.4 0 0 1 14 8 A1.4 1.4 0 0 1 11.2 8 Z"),
        Icon.Send => ("M3.6 7.4 L8 3 L12.4 7.4 M8 3 V13.4", ""),
        Icon.Stop => ("", "M5 3 H11 A2 2 0 0 1 13 5 V11 A2 2 0 0 1 11 13 H5 A2 2 0 0 1 3 11 V5 A2 2 0 0 1 5 3 Z"),
        Icon.Close => ("M4 4 L12 12 M12 4 L4 12", ""),
        Icon.Copy => ("M6.8 5.4 H12.2 A1.2 1.2 0 0 1 13.4 6.6 V13 A1.2 1.2 0 0 1 12.2 14.2 H6.8 A1.2 1.2 0 0 1 5.6 13 V6.6 A1.2 1.2 0 0 1 6.8 5.4 Z M3.2 10.8 A1 1 0 0 1 2.6 9.8 V3.2 A1.2 1.2 0 0 1 3.8 2 H9.4 A1.2 1.2 0 0 1 10.4 2.7", ""),
        Icon.Delete => ("M2.6 4.2 H13.4 M6 4.2 V2.6 H10 V4.2 M4 4.2 L4.7 13.8 H11.3 L12 4.2 M6.7 6.9 V11.1 M9.3 6.9 V11.1", ""),
        Icon.Search => ("M2.4 7 A4.6 4.6 0 0 1 11.6 7 A4.6 4.6 0 0 1 2.4 7 Z M10.4 10.4 L14 14", ""),
        Icon.Back => ("M10 3.4 L5.4 8 L10 12.6", ""),
        _ => ("M6 3.4 L10.6 8 L6 12.6", ""),
    };

    public static Gtk.DrawingArea New(Icon icon, double size)
    {
        var area = Gtk.DrawingArea.New();
        var (lines, solid) = Shape(icon);
        area.SetContentWidth((int)Math.Ceiling(size));
        area.SetContentHeight((int)Math.Ceiling(size));
        area.SetHalign(Gtk.Align.Center);
        area.SetValign(Gtk.Align.Center);
        area.SetCanTarget(false);
        // With the one it's given, and not the one above, which it would keep around for good.
        area.SetDrawFunc((self, on, wide, tall) =>
        {
            self.GetColor(out var color);
            on.SetSourceRgba(color.Red, color.Green, color.Blue, color.Alpha);
            var scale = Math.Min(wide, tall) / 16.0;
            on.Scale(scale, scale);
            if (solid.Length > 0)
            {
                Gsk.Path.Parse(solid)!.ToCairo(on);
                on.Fill();
            }
            if (lines.Length == 0) return;
            (on.LineWidth, on.LineCap, on.LineJoin) = (1.5, Cairo.LineCap.Round, Cairo.LineJoin.Round);
            Gsk.Path.Parse(lines)!.ToCairo(on);
            on.Stroke();
        });
        return area;
    }
}
