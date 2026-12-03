using SkiaSharp;
using UsageBar.Core;

namespace UsageBar.Desktop.Painting;

/// The bar as a free drop of liquid (see Painter.DrawDrop): a glossy black bead with the two gauges as rings, stretched while it flies,
/// flattened and spraying droplets when it hits a wall.
public static unsafe partial class SkiaPainter
{
    /// What the drop is doing: its speed (pixels per second, for the stretch), and a splash in progress (0 to 1 against `Wall`, or below 0 for none).
    public readonly record struct DropState(float Vx, float Vy, float Splash, Side Wall, bool SlimEnd);

    /// The drop's square canvas, in pixels, at a scale.
    public static int DropCanvas(float scale) => (int)Math.Ceiling(230 * scale);

    /// The drop's radius, in pixels, at a scale.
    public static float DropRadius(float scale) => 30 * scale;

    private static readonly float[] SprayAngle = [-72, -50, -31, -12, 9, 27, 46, 68], SprayReach = [0.55f, 1f, 0.7f, 0.9f, 0.62f, 1f, 0.78f, 0.5f], SpraySize = [0.2f, 0.27f, 0.17f, 0.3f, 0.22f, 0.25f, 0.19f, 0.16f];

    /// Draws the drop in the middle of `target` (a square DropCanvas(scale) wide, Bgra8888, premultiplied): clears it and paints the
    /// drop on a transparent background. Thrown, it stretches along its path and trails a tail; hitting a wall it flattens, sprays
    /// droplets that fall back, and ends as the shape the docked bar starts from. `crisp`: draw at 3x and shrink (as Draw).
    public static void DrawDrop(SKBitmap target, float scale, IReadOnlyList<ProviderUsage> usage, bool showRemaining, Look look, DropState d, bool crisp = false)
        => DrawDrop(target, scale, usage, showRemaining, look, d, crisp, null);

    // Observe the exact geometry submitted to Skia without replacing the canvas or the production painter.
    internal static void DrawDrop(SKBitmap target, float scale, IReadOnlyList<ProviderUsage> usage, bool showRemaining, Look look, DropState d, bool crisp, Action<SKRect>? sprayDrawn)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(usage);
        if (target.ColorType != SKColorType.Bgra8888 || target.AlphaType != SKAlphaType.Premul)
            throw new ArgumentException("The target must be Bgra8888, premultiplied.", nameof(target));
        if (target.Width != target.Height) throw new ArgumentException("The drop's canvas is square.", nameof(target));
        var px = target.Width;
        if (crisp && !_inSupersample)
        {
            const int k = 3; var big = px * k;
            try
            {
                using (var bmp = new SKBitmap(new SKImageInfo(big, big, SKColorType.Bgra8888, SKAlphaType.Premul)))
                {
                    _inSupersample = true;
                    try { DrawDrop(bmp, scale * k, usage, showRemaining, look, d, crisp: false, sprayDrawn); }
                    finally { _inSupersample = false; }
                    Shrink3((uint*)bmp.GetPixels(), big, big, (uint*)target.GetPixels(), px, px);
                }
            }
            finally { ReleaseBuffers(); }
            target.NotifyPixelsChanged();
            return;
        }
        using var g = new SKCanvas(target);
        g.Clear(SKColors.Transparent);
        SetT(g, SKMatrix.Identity);
        var c = new SKPoint(px / 2f, px / 2f); var r = DropRadius(scale);
        var speed = MathF.Sqrt(d.Vx * d.Vx + d.Vy * d.Vy);
        var splash = d.Splash >= 0; var sp = Math.Clamp(d.Splash, 0f, 1f);
        var contentAlpha = 1f;
        using (var black = Fill(SKColors.Black))
        {
            if (!splash)
            {
                // Flying: longer along the path, thinner across it, with two smaller beads trailing behind that the liquid filter melts into a tail.
                var k = 1f + Math.Min(speed / 3500f, 0.55f); var angle = speed > 1 ? MathF.Atan2(d.Vy, d.Vx) * 180f / MathF.PI : 0f;
                var st = g.Save(); g.Translate(c.X, c.Y); g.RotateDegrees(angle);
                g.DrawOval(R(-r * k, -r / MathF.Sqrt(k), 2 * r * k, 2 * r / MathF.Sqrt(k)), black);
                var tail = Math.Clamp((speed - 250f) / 1500f, 0f, 1f);
                if (tail > 0.02f)
                {
                    var r1 = r * 0.6f * tail; g.DrawOval(R(-r * k * 1.15f - r1, -r1, 2 * r1, 2 * r1), black);
                    var r2 = r * 0.34f * tail; g.DrawOval(R(-r * k * 1.15f - r * 0.95f * tail - r2, -r2, 2 * r2, 2 * r2), black);
                }
                g.RestoreToCount(st);
            }
            else
            {
                // Against the wall: n points back into the screen, tg runs along the wall. The bead slides onto the wall line and flattens.
                var n = d.Wall switch { Side.Left => new SKPoint(1, 0), Side.Right => new SKPoint(-1, 0), Side.Top => new SKPoint(0, 1), _ => new SKPoint(0, -1) };
                var tg = new SKPoint(-n.Y, n.X);
                var hit = Smooth(0f, 0.3f, sp); var settle = Smooth(0.45f, 1f, sp);
                var (aEnd, bEnd) = d.SlimEnd ? (33 * scale, 9 * scale) : (95 * scale, 66 * scale);
                var a = Lerp(Lerp(r, r * 2.1f, hit), aEnd, settle); var b = Lerp(Lerp(r, r * 0.55f, hit), bEnd, settle);
                var wall = new SKPoint(c.X - n.X * r, c.Y - n.Y * r);
                var bead = new SKPoint(c.X - n.X * r * hit, c.Y - n.Y * r * hit);
                var st = g.Save(); g.Translate(bead.X, bead.Y); g.RotateDegrees(MathF.Atan2(tg.Y, tg.X) * 180f / MathF.PI);
                g.DrawOval(R(-a, -b, 2 * a, 2 * b), black);
                g.RestoreToCount(st);
                var outward = MathF.Pow(Math.Max(0f, MathF.Sin(MathF.PI * Math.Min(1f, sp / 0.8f))), 0.8f); var shrink = 1f - Smooth(0.5f, 0.85f, sp);
                for (var i = 0; i < SprayAngle.Length; i++)
                {
                    var th = SprayAngle[i] * MathF.PI / 180f; var dist = r * (1.5f + 1.6f * SprayReach[i]) * outward; var rr = r * SpraySize[i] * shrink;
                    if (rr < 0.4f) continue;
                    var x = wall.X + (n.X * MathF.Cos(th) + tg.X * MathF.Sin(th)) * dist; var y = wall.Y + (n.Y * MathF.Cos(th) + tg.Y * MathF.Sin(th)) * dist;
                    var oval = R(x - rr, y - rr, 2 * rr, 2 * rr);
                    sprayDrawn?.Invoke(oval);
                    g.DrawOval(oval, black);
                }
                contentAlpha = 1f - Smooth(0f, 0.22f, sp);
            }
        }
        // Only the box the liquid is in: a held or flying drop fills a small part of the canvas, which is sized for the splash.
        var blur = Math.Max(2, (int)Math.Round(4f * scale)); var box0 = 0; var boxN = px;
        if (!splash)
        {
            var k = 1f + Math.Min(speed / 3500f, 0.55f); var tail = Math.Clamp((speed - 250f) / 1500f, 0f, 1f);
            var reach = r * k * 1.15f + r * (0.95f + 2 * 0.34f) * tail;            // the far end of the tail, in any direction (it turns with the path)
            box0 = Math.Max(0, (int)Math.Floor(c.X - reach) - 2 * blur - 2); boxN = Math.Min(px, (int)Math.Ceiling(c.X + reach) + 2 * blur + 2) - box0;
        }
        Liquify((uint*)target.GetPixels(), px, box0, box0, boxN, boxN, blur, Math.Max(look.Opacity, 0.35f), look.Outline);   // never fully see-through: a free drop must stay findable
        if (contentAlpha < 0.03f) return;
        int A(int alpha) => (int)(alpha * contentAlpha);

        // The two gauges as rings around the middle: outer = first provider, inner = second.
        var stroke = r * 0.15f;
        for (var i = 0; i < Math.Clamp(usage.Count, 1, 2); i++)
        {
            var rad = r * (0.66f - 0.27f * i); var rect = R(c.X - rad, c.Y - rad, 2 * rad, 2 * rad);
            using (var track = Stroke(Track.WithAlpha((byte)A(255)), stroke)) g.DrawOval(rect, track);
            if (i >= usage.Count || usage[i].Primary is not { } p) continue;
            var fraction = (showRemaining ? p.Remaining : p.Used) / 100.0; if (fraction <= 0.004) continue;
            var color = p.Remaining < 15 ? Low : look.Mono ? (i == 0 ? new SKColor(0xF2, 0xF2, 0xF2) : new SKColor(0xB4, 0xB4, 0xBC)) : Brand(usage[i].Id, look);
            using var pen = Stroke(color.WithAlpha((byte)A(255)), stroke, SKStrokeCap.Round);
            g.DrawArc(rect, -90, (float)Math.Min(359.9, 360 * fraction), false, pen);
        }
        // Gloss, lit from the top left: a bright rim, a soft glint and a faint reflected rim opposite, like a bead of liquid metal.
        var inner = R(c.X - r + 3.4f * scale, c.Y - r + 3.4f * scale, 2 * (r - 3.4f * scale), 2 * (r - 3.4f * scale));
        using (var rim = Stroke(new SKColor(255, 255, 255, (byte)A(170)), 1.8f * scale, SKStrokeCap.Round)) g.DrawArc(inner, 196, 78, false, rim);
        using (var back = Stroke(new SKColor(200, 215, 255, (byte)A(60)), 1.4f * scale, SKStrokeCap.Round)) g.DrawArc(inner, 22, 62, false, back);
        var gs = g.Save(); g.Translate(c.X - r * 0.36f, c.Y - r * 0.5f); g.RotateDegrees(-38);
        using (var glint = Fill(new SKColor(255, 255, 255, (byte)A(120)))) g.DrawOval(R(-r * 0.2f, -r * 0.075f, r * 0.4f, r * 0.15f), glint);
        g.RestoreToCount(gs);
    }
}
