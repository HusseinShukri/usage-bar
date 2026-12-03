using SkiaSharp;
using UsageBar.Core;

namespace UsageBar.Desktop.Painting;

/// The small view of the bar in the settings window's preview box (a port of BarWindow.PaintPreview).
public static class SkiaPreview
{
    /// Draws the small view of the bar into the settings window's preview box, docked to the same edge as the real bar. Its size follows
    /// the size setting (the largest is as large as fits, and no more than 1.3 times real size in the small box: a taller box allows more
    /// in step). Reports where each gauge and its text are, and where the bar's body is (`bar`), in the box's units, so they can be dragged.
    /// `g`: the panel's canvas, as SkiaPanelPainter.Draw leaves it (its world transform may only scale and shift; the clip to the box stays).
    public static IReadOnlyList<SmallHit> PaintPreview(SKCanvas g, Area box, float scale, IReadOnlyList<ProviderUsage> rows, BarSettings st, Side side, out Area bar)
    {
        ArgumentNullException.ThrowIfNull(g);
        ArgumentNullException.ThrowIfNull(st);
        var look = new SkiaPainter.Look(1f, st.MonoColors, false, 1f, side, st.LimitNames, st.ShowNumbers, st.ColorBlindSafe, st.OutlineTint);
        var unit = SkiaPainter.Metrics.For(1f, rows, st.LimitNames, st.ShowNumbers, st.TextPlace, st.ShowRemaining, st.ColorBlindSafe);
        var (w1, h1, _) = SkiaPainter.Canvas(unit, 0f, look);
        var fit = Math.Min(1.3f * box.H / PanelLayout.PreviewH, Math.Min((box.W - 20) / w1, (box.H - 20) / h1)) * ProviderView.PreviewGrow(st.SizePercent);
        var m = unit with { Scale = scale * fit };
        var (w, h, _) = SkiaPainter.Canvas(m, 0f, look);
        var hits = new List<SmallHit>();
        using var picture = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        SkiaPainter.Draw(picture, m, 0f, 0f, rows, st.ShowRemaining, DateTimeOffset.Now, new Dictionary<string, string>(), look, crisp: false, probe: hits);
        float bx = box.X * scale, by = box.Y * scale, bw = box.W * scale, bh = box.H * scale;
        var px = (float)Math.Round(side == Side.Right ? bx + bw - w : side == Side.Left ? bx : bx + (bw - w) / 2);
        var py = (float)Math.Round(side == Side.Top ? by : side == Side.Bottom ? by + bh - h : by + (bh - h) / 2);
        // pixel for pixel; the clip to the box stays. Only a shift is kept (set when just a part of the window is being painted).
        var world = SKMatrix.Concat(SkiaPainter.PixelOffsetInverse, g.TotalMatrix);
        var state = g.Save();
        g.ResetMatrix();
        g.DrawBitmap(picture, (float)Math.Round(px + world.TransX), (float)Math.Round(py + world.TransY));
        g.RestoreToCount(state);
        // the body: as deep as the bar is thick, from the edge it is docked to (the picture can be wider than the body)
        var closed = m.At(0f, look); var depth = side.IsVertical() ? closed.FrameAt(0f, false, 1f).W : closed.StripAt(0f, false, 1f).D;
        bar = side switch
        {
            Side.Right => new Area((px + w - depth) / scale, py / scale, depth / scale, h / scale), Side.Left => new Area(px / scale, py / scale, depth / scale, h / scale),
            Side.Top => new Area(px / scale, py / scale, w / scale, depth / scale), _ => new Area(px / scale, (py + h - depth) / scale, w / scale, depth / scale),
        };
        return hits.Select(k => new SmallHit(k.Id, (k.Cx + px) / scale, (k.Cy + py) / scale, k.R / scale,
            k.Text.W <= 0 ? default : new Area((k.Text.X + px) / scale, (k.Text.Y + py) / scale, k.Text.W / scale, k.Text.H / scale))).ToList();
    }
}
