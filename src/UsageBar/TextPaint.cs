using System.Drawing;
using System.Drawing.Drawing2D;

namespace UsageBar;

/// One place that draws text. GDI+ "grid-fit" text on a see-through surface comes out blocky, so text is drawn as vector outlines
/// (smooth, no hinting). When the body is made see-through, a soft dark halo is drawn behind the text so it stays readable on any wallpaper.
internal static class TextPaint
{
    /// Alpha (0 to 255) and width of the dark halo behind text. 0 turns it off.
    [ThreadStatic] public static int HaloAlpha;
    [ThreadStatic] public static float HaloWidth;

    public static void Draw(Graphics g, string text, Font font, Brush brush, float x, float y, StringFormat fmt)
    {
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, new PointF(x, y), fmt);
        Fill(g, path, brush);
    }

    public static void Draw(Graphics g, string text, Font font, Brush brush, RectangleF area, StringFormat fmt)
    {
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, area, fmt);
        Fill(g, path, brush);
    }

    private static void Fill(Graphics g, GraphicsPath path, Brush brush)
    {
        var previous = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
        if (HaloAlpha > 6)
        {
            using var halo = new Pen(Color.FromArgb(HaloAlpha, 0, 0, 0), Math.Max(1.5f, HaloWidth)) { LineJoin = LineJoin.Round };
            g.DrawPath(halo, path);
        }
        g.FillPath(brush, path);
        g.SmoothingMode = previous;
    }
}
