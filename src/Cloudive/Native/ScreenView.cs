using System.Drawing;

namespace Cloudive.Native;

/// <summary>One monitor, and the mapping between its real pixels and the scaled screenshots models work from.</summary>
public sealed partial class ScreenView
{
    public Rectangle Bounds { get; }
    public int ShotWidth { get; }
    public int ShotHeight { get; }

    public ScreenView(Rectangle bounds, int maxEdge)
    {
        Bounds = bounds;
        var scale = Math.Min(1.0, (double)maxEdge / Math.Max(bounds.Width, bounds.Height));
        ShotWidth = (int)Math.Round(bounds.Width * scale);
        ShotHeight = (int)Math.Round(bounds.Height * scale);
    }

    /// <summary>Maps screenshot pixels to real pixels, aiming for the middle of the area each one covers.</summary>
    /// <exception cref="ArgumentException">The point is outside the screenshot.</exception>
    public Px ToScreen(Px p)
    {
        if (p.X < 0 || p.Y < 0 || p.X > ShotWidth || p.Y > ShotHeight)
            throw new ArgumentException($"({p.X}, {p.Y}) is outside the {ShotWidth}x{ShotHeight} screenshot.");
        return new Px(
            Bounds.Left + Math.Min(Bounds.Width - 1, (int)((p.X + 0.5) * Bounds.Width / ShotWidth)),
            Bounds.Top + Math.Min(Bounds.Height - 1, (int)((p.Y + 0.5) * Bounds.Height / ShotHeight)));
    }

    public Px FromScreen(Px p) => new(
        Math.Clamp((p.X - Bounds.Left) * ShotWidth / Bounds.Width, 0, ShotWidth - 1),
        Math.Clamp((p.Y - Bounds.Top) * ShotHeight / Bounds.Height, 0, ShotHeight - 1));

    /// <summary>The real pixels between two corners given in screenshot pixels, and the size to show them at.</summary>
    /// <exception cref="ArgumentException">The corners are too close together, or outside the screenshot.</exception>
    public (Rectangle Region, int Width, int Height) CloseUp(Px a, Px b)
    {
        var (p, q) = (ToScreen(a), ToScreen(b));
        var region = Rectangle.FromLTRB(Math.Min(p.X, q.X), Math.Min(p.Y, q.Y), Math.Max(p.X, q.X) + 1, Math.Max(p.Y, q.Y) + 1);
        if (region.Width < 8 || region.Height < 8) throw new ArgumentException("The zoom region is too small.");
        var scale = Math.Min((double)ShotWidth / region.Width, (double)ShotHeight / region.Height);
        return (region, Math.Max(1, (int)(region.Width * scale)), Math.Max(1, (int)(region.Height * scale)));
    }
}
