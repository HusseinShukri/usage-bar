using SkiaSharp;
using UsageBar.Core;

namespace UsageBar.Desktop.Painting;

/// Draws the live preview into the settings window's box (unscaled units; `scale` is the pixels per unit of the surface) and says where
/// each gauge and its text ended up, in the same units. `bar`: where the bar's body is. (See PreviewPainter in SettingsPanel.cs.)
public delegate IReadOnlyList<SmallHit> PreviewPainter(SKCanvas g, Area box, float scale, out Area bar);

/// What the preview is showing right now, shared between the window (pointer) and the painter (highlights).
public sealed class PreviewState
{
    public PreviewPainter? Paint;
    public IReadOnlyList<SmallHit> Hits = [];
    public Area Bar;                                 // the bar's body in the preview
    public Func<Side>? Side;                         // the edge it is on: the size handle sits on the opposite edge of the body
    public Func<TextPlace>? Place;                   // where the text is: the x on each gauge sits at the corner away from it
    public (string Kind, string Id)? Hot, Grab;      // under the pointer, and being dragged
}

/// Draws the settings panel in the same dark, rounded style as the bar (a port of src/UsageBar/PanelPainter.cs). Works in unscaled
/// units (the caller gives the scale). The target is the canvas of a Bgra8888, premultiplied SKBitmap of pxW x pxH pixels; the
/// canvas' own matrix is not used (everything is placed in the bitmap's pixels, as on Windows).
public static unsafe class SkiaPanelPainter
{
    private static readonly SKColor Panel = new(0x0C, 0x0B, 0x0E, 0xFD),
        Track = new(0x3A, 0x3A, 0x40), Soft = new(0x18, 0x17, 0x1B), SoftHover = new(0x34, 0x34, 0x3A),
        Accent = new(0xFF, 0x87, 0x39), Dim = new(0x8E, 0x8E, 0x96), Red = new(0xFF, 0x6B, 0x6B), White = SKColors.White;

    private static SKRect R(float x, float y, float w, float h) => new(x, y, x + w, y + h);
    private static SKRect R(Area a) => new(a.X, a.Y, a.Right, a.Bottom);
    private static SKColor A(int alpha, SKColor c) => c.WithAlpha((byte)alpha);
    private static SKPaint Fill(SKColor c) => SkiaPainter.Fill(c);
    private static SKPaint Pen(SKColor c, float width, SKStrokeCap cap = SKStrokeCap.Butt, SKStrokeJoin join = SKStrokeJoin.Miter) => SkiaPainter.Stroke(c, width, cap, join);

    /// A GDI+ DashStyle.Dash pen on a closed figure: dashes 3 widths long with gaps of 1 width and flat caps. GDI+ does not start the
    /// pattern at the figure's first point: it starts it at the start of the figure's last segment (the closing line, or, when that has
    /// no length, the last piece of its own flattening of the last curve), runs once round, and cuts the last dash where it began.
    /// (Measured: GraphicsPath.Widen on lines, rectangles and triangles; Graphics.DrawPath into bitmaps for capsules of radius 10 to
    /// 250 device pixels, with and without a world transform.)
    /// `last`: the length of that last segment in the figure's units. The dashes are cut out with SKPathMeasure and stroked plainly.
    private static void DrawDashed(SKCanvas g, SKPath figure, SKColor color, float width, float last)
    {
        using var pen = Pen(color, width);
        float period = 4 * width, on = 3 * width;
        using var measure = new SKPathMeasure(figure, true);
        var length = measure.Length; if (length <= 0) return;
        var s0 = length - Math.Clamp(last, 0, length);
        using var dashes = new SKPath();
        for (var a = s0; a < s0 + length - 1e-4f; a += period)
        {
            float from = a, to = Math.Min(a + on, s0 + length);
            if (from >= length) { from -= length; to -= length; }
            if (to <= length) measure.GetSegment(from, to, dashes, true);
            else { measure.GetSegment(from, length, dashes, true); measure.GetSegment(0, to - length, dashes, false); }      // one dash across the seam
        }
        g.DrawPath(dashes, pen);
    }

    /// How many device pixels one unit is on `g` (the panel is only scaled and shifted).
    private static float DeviceScale(SKCanvas g) => g.TotalMatrix.ScaleX;

    /// The last segment of Round(x, y, w, h, r) as GDI+ dashes it (see DrawDashed): the closing line down the left side, or, for a
    /// capsule whose ends are full half circles, the last piece of GDI+'s flattening of the bottom-left corner.
    private static float RoundLast(SKCanvas g, float w, float h, float r)
    {
        var d = Math.Min(2 * r, Math.Min(w, h)); var k = DeviceScale(g);
        return (h - d) * k > 1f / 32 ? h - d : LastChord(d / 2 * k) / k;
    }

    /// GDI+ flattens a curve before dashing it, in device pixels: each Bezier is halved until both control points lie within a quarter
    /// of a pixel of its chord (FlatnessDefault; fitted to DrawPath for 8 radii from 10 to 250 px: any tolerance from 0.232 to 0.26 gives
    /// every last piece within 0.3 px of GraphicsPath.Flatten's and of the dash positions drawn). The length of the last piece of a
    /// quarter circle of `radius` device pixels.
    private static float LastChord(float radius)
    {
        const double tol = 0.245, kappa = 0.5522847498307936;          // 4/3 tan(pi/8): a quarter circle as one cubic Bezier
        // the quarter from the bottom (0, 1) to the left (-1, 0) of a unit circle, scaled
        double x0 = 0, y0 = radius, x1 = -kappa * radius, y1 = radius, x2 = -radius, y2 = kappa * radius, x3 = -radius, y3 = 0;
        for (var depth = 0; depth < 16; depth++)
        {
            double dx = x3 - x0, dy = y3 - y0, len = Math.Sqrt(dx * dx + dy * dy);
            if (len <= 0) break;
            double d1 = Math.Abs(dx * (y0 - y1) - (x0 - x1) * dy) / len, d2 = Math.Abs(dx * (y0 - y2) - (x0 - x2) * dy) / len;
            if (Math.Max(d1, d2) <= tol) break;
            // keep the second half (de Casteljau at t = 1/2)
            double ax = (x0 + x1) / 2, ay = (y0 + y1) / 2, bx = (x1 + x2) / 2, by = (y1 + y2) / 2, cx = (x2 + x3) / 2, cy = (y2 + y3) / 2;
            double ex = (bx + cx) / 2, ey = (by + cy) / 2, fx = ((ax + bx) / 2 + ex) / 2, fy = ((ay + by) / 2 + ey) / 2;
            x0 = fx; y0 = fy; x1 = ex; y1 = ey; x2 = cx; y2 = cy;
        }
        return (float)Math.Sqrt((x3 - x0) * (x3 - x0) + (y3 - y0) * (y3 - y0));
    }

    /// A rounded rectangle the GDI+ way (four 90 degree arcs joined by lines, from the left end of the top-left corner, clockwise).
    public static SKPath Round(float x, float y, float w, float h, float r)
    {
        var d = Math.Min(2 * r, Math.Min(w, h)); var p = new SKPath();
        p.ArcTo(R(x, y, d, d), 180, 90, false); p.ArcTo(R(x + w - d, y, d, d), 270, 90, false); p.ArcTo(R(x + w - d, y + h - d, d, d), 0, 90, false); p.ArcTo(R(x, y + h - d, d, d), 90, 90, false);
        p.Close(); return p;
    }

    /// An ellipse as GDI+ AddEllipse makes it: starting at its right end, clockwise (matters for dashes).
    private static SKPath Ellipse(float x, float y, float w, float h) { var p = new SKPath(); p.AddOval(R(x, y, w, h), SKPathDirection.Clockwise); return p; }

    /// GDI+ AddString in a layout rectangle with GenericTypographic, NoWrap, `align` across and centred down.
    internal static void Text(SKCanvas g, string text, SKFont font, SKColor color, SKRect area, SkiaPainter.Align align)
    {
        font.GetFontMetrics(out var fm);
        var lineH = fm.Descent - fm.Ascent + fm.Leading;
        var y = area.Top + (area.Height - lineH) / 2;
        var x = align switch { SkiaPainter.Align.Far => area.Right, SkiaPainter.Align.Center => area.Left + area.Width / 2, _ => area.Left };
        SkiaPainter.Text(g, text, font, color, x, y, align, false, default);
    }

    private const SkiaPainter.Align Near = SkiaPainter.Align.Near, Far = SkiaPainter.Align.Far, Center = SkiaPainter.Align.Center;

    /// Bold, full-contrast tile labels in both states; the artwork carries the selection cue.
    private static void TileName(SKCanvas g, string s, SKRect a)
    {
        using var font = SkiaPainter.Fonts.Bold(12f);
        Text(g, s, font, new SKColor(0xE2, 0xE2, 0xEA), a, Center);
    }

    /// A group of settings, the same on both tabs: a dark rounded frame with an accent dot and the group's name at its top left.
    private static void GroupFrame(SKCanvas g, Area b, string title, SKFont font)
    {
        using var frame = Round(b.X - 6, b.Y - 2, b.W + 12, b.H + 4, 11);
        using (var fill = Fill(new SKColor(20, 17, 20))) g.DrawPath(frame, fill);
        using (var rim = Pen(new SKColor(84, 76, 82), .75f)) g.DrawPath(frame, rim);
        using (var marker = Fill(Accent)) g.DrawOval(R(b.X + 3, b.Y + 8, 4, 4), marker);
        Text(g, title, font, White, R(b.X + 13, b.Y, b.W - 13, 20), Near);
    }

    /// A caption on the Look tab that heads a group of chips ("Bar outline", "<provider> rings").
    private static bool IsGroup(Control c) => c.Kind == ControlKind.Caption && (c.Id == "outline:title" || c.Id.StartsWith("limits:", StringComparison.Ordinal));

    /// Such a caption with the chips, colour dots and open colour choices under it, down to the next group.
    private static Area GroupArea(IReadOnlyList<Control> controls, Control head)
    {
        float bottom = head.Bounds.Bottom; var after = false;
        foreach (var c in controls)
        {
            if (ReferenceEquals(c, head)) { after = true; continue; }
            if (!after) continue;
            if (c.Kind is not (ControlKind.Chip or ControlKind.Swatch or ControlKind.Pick)) break;
            bottom = Math.Max(bottom, c.Bounds.Bottom);
        }
        return new(head.Bounds.X, head.Bounds.Y, head.Bounds.W, bottom - head.Bounds.Y);
    }

    /// A choice or switch in the look of the Position artwork: a dark rounded tile in a plain rim; the chosen one (or a switch that is
    /// on) has the orange-to-pink line with its glow instead.
    private static void TileFrame(SKCanvas g, float cx, float top, float w, float h, bool chosen, bool hover = false)
    {
        var x = cx - w / 2;
        using var tile = Round(x + 0.5f, top + 0.5f, w - 1, h - 1, Math.Min(9.6f, h * 0.36f));
        // GDI+ LinearGradientBrush(rect, c1, c2, 90): top to bottom of the rect, tiled beyond it
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(x, top - 1), new SKPoint(x, top - 1 + h + 2), [new SKColor(26, 20, 26), new SKColor(10, 10, 15)], null, SKShaderTileMode.Repeat))
        using (var face = Fill(SKColors.Black)) { face.Shader = shader; g.DrawPath(tile, face); }
        if (!chosen) { using var rim = Pen(hover ? new SKColor(168, 162, 170) : new SKColor(96, 92, 98), .8f); g.DrawPath(tile, rim); return; }
        foreach (var (width, alpha) in new[] { (6f, 14), (3.8f, 30), (2.3f, 54) }) { using var glow = Pen(new SKColor(255, 104, 62, (byte)alpha), width); g.DrawPath(tile, glow); }
        using var ink = SKShader.CreateLinearGradient(new SKPoint(x, top), new SKPoint(x + w, top + h), [new SKColor(255, 156, 76), new SKColor(246, 70, 112)], null, SKShaderTileMode.Repeat);
        using var line = Pen(SKColors.Black, 1.15f); line.Shader = ink; g.DrawPath(tile, line);
    }

    /// The picture on such a tile, in the artwork's own terms: a small screen in a light rim, white strokes, and the bar as an orange
    /// pill at the screen's right edge. `id`: the control; `i`: which of its choices.
    private static void TileGlyph(SKCanvas g, string id, int i, float cx, float cy, float h)
    {
        using var ink = Pen(White, 1.6f, SKStrokeCap.Round, SKStrokeJoin.Round);
        using var frame = Pen(new SKColor(0xC8, 0xC8, 0xCE, 0xD8), 1.3f); using var pane = Fill(new SKColor(0x2A, 0x2B, 0x31));
        using var mark = Fill(Accent); using var white = Fill(new SKColor(0xF2, 0xF2, 0xF4));
        void Screen(float sx, float sy, float sw, float sh, SKPaint? edge = null) { using var p = Round(sx, sy, sw, sh, 4.5f); g.DrawPath(p, pane); g.DrawPath(p, edge ?? frame); }
        void Pill(float w = 5, float tall = 13) { using var p = Round(cx + 20 - 3.5f - w, cy - tall / 2, w, tall, Math.Min(2.5f, w / 2)); g.DrawPath(p, mark); }
        void Poly(SKPoint[] pts, SKPaint paint, bool close) { using var p = new SKPath { FillType = SKPathFillType.EvenOdd }; p.AddPoly(pts, close); g.DrawPath(p, paint); }
        switch (id)
        {
            case "idle":
            {
                // how the bar rests on its edge: open with its details, as gauges, as a sliver, or as a sliver that opens on a click
                Screen(cx - 20, cy - 12, 40, 24);
                using var dark = Pen(new SKColor(0x4A, 0x1E, 0x08), 1.7f, SKStrokeCap.Round); using var dot = Fill(new SKColor(0x4A, 0x1E, 0x08));
                if (i == 0) { Pill(17, 16); float bx = cx + 20 - 3.5f - 17; g.DrawLine(bx + 4, cy - 3, bx + 13, cy - 3, dark); g.DrawLine(bx + 4, cy + 3, bx + 10, cy + 3, dark); }
                else if (i == 1) { Pill(7.5f, 16); float bx = cx + 20 - 3.5f - 3.75f; g.DrawOval(R(bx - 1.7f, cy - 5.2f, 3.4f, 3.4f), dot); g.DrawOval(R(bx - 1.7f, cy + 1.8f, 3.4f, 3.4f), dot); }
                else Pill(3.6f, 13);
                if (i == 3) { using var ring = Pen(White, 1.4f); g.DrawOval(R(cx - 6.2f, cy - 2.2f, 4.4f, 4.4f), white); g.DrawOval(R(cx - 9.5f, cy - 5.5f, 11, 11), ring); }
                break;
            }
            case "interval":
            {
                // a clock face with the minutes shaded
                var minutes = BarSettings.Intervals[Math.Min(i, BarSettings.Intervals.Length - 1)]; var r = h / 2 - 4f; var sweep = Math.Max(6f, minutes * 6f);
                g.DrawOval(R(cx - r, cy - r, 2 * r, 2 * r), pane); g.DrawArc(R(cx - r, cy - r, 2 * r, 2 * r), -90, sweep, true, mark); g.DrawOval(R(cx - r, cy - r, 2 * r, 2 * r), frame);
                using var hand = Pen(White, 1.5f, SKStrokeCap.Round); var ang = (sweep - 90) * MathF.PI / 180f;
                g.DrawLine(cx, cy, cx, cy - r + 2, hand); g.DrawLine(cx, cy, cx + (r - 2) * MathF.Cos(ang), cy + (r - 2) * MathF.Sin(ang), hand);
                break;
            }
            case "speed":
            {
                // how the bar comes out of the edge: slowly, as a wave; fast, with speed lines; or at once, as a flash
                if (i == 0) { var pts = new SKPoint[25]; for (var k = 0; k < pts.Length; k++) { var u = k / 24f; pts[k] = new SKPoint(cx - 13 + 26 * u, cy + 4.2f * MathF.Sin(u * MathF.PI * 4)); } Poly(pts, ink, false); }
                else if (i == 1) { foreach (var (dy, from) in new[] { (-5f, -4f), (0f, -13f), (5f, -8f) }) g.DrawLine(cx + from, cy + dy, cx + 13, cy + dy, ink); }
                else Poly([new(cx + 2.4f, cy - 8.5f), new(cx - 5.5f, cy + 1.3f), new(cx - 0.5f, cy + 1.3f), new(cx - 2.4f, cy + 8.5f), new(cx + 5.5f, cy - 1.3f), new(cx + 0.5f, cy - 1.3f)], white, true);
                break;
            }
            case "ontop":        // two windows, and the bar over both
            {
                using var back = Pen(new SKColor(0xC8, 0xC8, 0xCE, 0x78), 1.3f);
                Screen(cx - 20, cy - 13, 28, 17, back); Screen(cx - 11, cy - 6, 31, 19);
                using var p = Round(cx + 11.5f, cy - 11, 5, 16, 2.5f); using var gap = Pen(new SKColor(0x14, 0x12, 0x16), 1.6f); g.DrawPath(p, gap); g.DrawPath(p, mark);
                break;
            }
            case "forecast":     // a warning sign beside the bar
                Screen(cx - 20, cy - 12, 40, 24); Pill();
                Poly([new(cx - 5, cy - 7), new(cx - 13, cy + 6), new(cx + 3, cy + 6)], ink, true);
                g.DrawLine(cx - 5, cy - 2.4f, cx - 5, cy + 1, ink); g.DrawOval(R(cx - 6, cy + 2.6f, 2, 2), white);
                break;
            case "fullscreen":   // a video over the whole screen, and the bar only a hollow outline: it is hidden while this plays
            {
                Screen(cx - 20, cy - 12, 40, 24);
                Poly([new(cx - 9, cy - 6), new(cx + 1.5f, cy), new(cx - 9, cy + 6)], white, true);
                using var gone = Pen(Accent, 1.2f); using var p = Round(cx + 20 - 8.5f, cy - 6.5f, 5, 13, 2.5f); g.DrawPath(p, gone);
                break;
            }
            default:             // "autostart": the power sign, and the bar already there
                Screen(cx - 20, cy - 12, 40, 24); Pill();
                g.DrawArc(R(cx - 10.5f, cy - 5, 11, 11), -60, 300, false, ink); g.DrawLine(cx - 5, cy - 6.5f, cx - 5, cy - 0.5f, ink);
                break;
        }
    }

    // The pictures the window uses: loaded when it first paints them, freed when it closes (one window, one UI thread, as on Windows).
    private static SKImage? _wave, _places;

    /// Frees the pictures (call when the window closes; they are loaded again when next painted).
    public static void Release() { _wave?.Dispose(); _wave = null; _places?.Dispose(); _places = null; }

    private static SKImage Picture(ref SKImage? kept, string file)
    {
        if (kept is not null) return kept;
        using var stream = typeof(SkiaPanelPainter).Assembly.GetManifestResourceStream("UsageBar.Assets." + file) ?? throw new InvalidOperationException("missing resource " + file);
        using var data = SKData.Create(stream);
        return kept = SKImage.FromEncodedData(data) ?? throw new InvalidOperationException("cannot decode " + file);
    }

    /// One Position choice, from the artwork in Assets/PositionTiles.png (four cells side by side, each a tile with its glowing
    /// orange-to-pink line and room for the glow). The chosen tile is drawn whole; the others without the line, in a plain rim.
    private static void PlaceTile(SKCanvas g, int choice, bool chosen, float cx, float top, float side)
    {
        const float cellW = 200, cellH = 203, pitch = 202, room = 13.2f, tileW = cellW - 2 * room, corner = 34.8f;   // measured on the picture, in its pixels
        var k = side / tileW; var art = Picture(ref _places, "PositionTiles.png");
        var dest = R(cx - cellW * k / 2, top - room * k, cellW * k, cellH * k);
        var state = g.Save();
        const float inset = 6;      // inside the line and its glow
        using var face = Round(dest.Left + (room + inset) * k, dest.Top + (room + inset) * k, (tileW - 2 * inset) * k, (cellH - 2 * room - 2 * inset) * k, (corner - inset) * k);
        if (!chosen) g.ClipPath(face, SKClipOperation.Intersect, false);
        DrawPicture(g, art, R(choice * pitch, 0, cellW, cellH), dest, highQuality: true);
        g.RestoreToCount(state);
        if (!chosen) { using var rim = Pen(new SKColor(96, 92, 98), .8f); g.DrawPath(face, rim); }
    }

    /// GDI+ InterpolationMode.HighQualityBicubic (Keys cubic, a = -0.5) or its default, Bilinear.
    private static SKSamplingOptions ImageSampling(bool HighQuality) =>
        HighQuality ? new SKSamplingOptions(SKCubicResampler.CatmullRom) : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);

    /// GDI+ DrawImage(image, dest, src) with PixelOffsetMode.None (the default): it samples the picture with its pixel centres on whole
    /// coordinates, Skia on half ones, so the picture lands half a source pixel up and left of where Skia puts it. The source rectangle
    /// is moved to match (measured on the preview's wave picture: 0.5 x 3.15 and 0.5 x 5.3 device pixels at scale 2; region MAD
    /// 1.42 before, 0.27 after).
    private static void DrawPicture(SKCanvas g, SKImage image, SKRect src, SKRect dest, bool highQuality)
    {
        using var paint = new SKPaint { IsAntialias = true };
        // Bilinear (the wave): half a pixel both ways. HighQualityBicubic (the Position artwork, a cell cut from a strip of four, full
        // height): fitted over the four tiles at scale 2 by trying offsets 0 to 1 in steps of 0.05-0.25: (0, 0.5) gives the least
        // difference (region MAD 0.66 against 1.47 for (0.5, 0.5) and 1.82 for none); at scale 1.25 the offset hardly matters.
        src.Offset(highQuality ? 0f : 0.5f, 0.5f);
        g.DrawImage(image, src, dest, ImageSampling(highQuality), paint);
    }

    [ThreadStatic] private static bool _inSupersample;

    // A setting that is on, or a chosen picture: a dark tint of the accent colour, and the brighter accent drawn on it.
    private static readonly SKColor Tint = new(0x30, 0x1A, 0x15), TintInk = new(0xFF, 0x8A, 0x5C);

    // Set while only a part is being painted: where that part starts on the 3x picture, and its box in panel units (controls outside it are skipped).
    [ThreadStatic] private static SKPoint? _partOrigin;
    [ThreadStatic] private static Area _partBox;

    /// Paints only the part of the panel inside `part` (panel units) onto a picture that already holds the rest, exactly as a full
    /// Draw would. A highlight moving from one row to the next costs a few ms this way instead of the whole window.
    public static void DrawPart(SKCanvas g, float scale, IReadOnlyList<Control> controls, float height, SettingsModel model, string? hover, string? pressed, int pxW, int pxH,
        float width, PreviewState? preview, Area part)
    {
        ArgumentNullException.ThrowIfNull(g);
        const float reach = 8;            // a highlight may reach this far past its control (a row's is 6 wider on each side)
        int l = Math.Max(0, (int)Math.Floor((part.X - reach) * scale)), t = Math.Max(0, (int)Math.Floor((part.Y - reach) * scale));
        int r = Math.Min(pxW, (int)Math.Ceiling((part.Right + reach) * scale)), b = Math.Min(pxH, (int)Math.Ceiling((part.Bottom + reach) * scale));
        if (r > l && b > t) DrawBox(g, scale, controls, height, model, hover, pressed, pxW, pxH, width, preview, l, t, r, b);
    }

    /// Paints the pixels l..r, t..b of the panel: drawn three times larger off to the side and shrunk onto `g` (smooth edges and text).
    private static void DrawBox(SKCanvas g, float scale, IReadOnlyList<Control> controls, float height, SettingsModel model, string? hover, string? pressed, int pxW, int pxH,
        float width, PreviewState? preview, int l, int t, int r, int b)
    {
        const int k = 3, margin = 6;      // the margin is drawn too but not copied: the smooth shrink looks at a few neighbouring pixels
        int ol = Math.Max(0, l - margin), ot = Math.Max(0, t - margin), or = Math.Min(pxW, r + margin), ob = Math.Min(pxH, b + margin);
        int bw = (or - ol) * k, bh = (ob - ot) * k;
        using var big = new SKBitmap(new SKImageInfo(bw, bh, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var bg = new SKCanvas(big))
        {
            _inSupersample = true; _partOrigin = new SKPoint(ol * k, ot * k); _partBox = new Area(ol / scale - 2, ot / scale - 2, (or - ol) / scale + 4, (ob - ot) / scale + 4);
            try { Draw(bg, scale * k, controls, height, model, hover, pressed, bw, bh, crisp: false, width, preview); } finally { _inSupersample = false; _partOrigin = null; }
        }
        using var small = new SKBitmap(new SKImageInfo(or - ol, ob - ot, SKColorType.Bgra8888, SKAlphaType.Premul));
        SkiaPainter.Shrink3((uint*)big.GetPixels(), bw, bh, (uint*)small.GetPixels(), or - ol, ob - ot);
        small.NotifyPixelsChanged();
        // GDI+ DrawImage(HighQualityBicubic, SourceCopy) clipped to the box: the pixels l..r, t..b are replaced, nothing else changes
        var state = g.Save();
        g.ResetMatrix();
        g.ClipRect(new SKRect(l, t, r, b), SKClipOperation.Intersect, false);
        using (var copy = new SKPaint { BlendMode = SKBlendMode.Src }) g.DrawBitmap(small, ol, ot, copy);
        g.RestoreToCount(state);
    }

    /// Height of one band of a full repaint, in pixels: the whole window at three times its size is 15 MB for a moment; in bands the
    /// largest piece is about 6 MB. USAGEBAR_NOBANDS=1 paints in one piece (to compare the two).
    internal static readonly int Band = Environment.GetEnvironmentVariable("USAGEBAR_NOBANDS") == "1" ? int.MaxValue : 320;

    /// Picture choices and segmented rows have selection feedback, but no hover feedback.
    public static bool PaintsHover(ControlKind kind) => kind is ControlKind.Slider or ControlKind.Add or ControlKind.IconToggle
        or ControlKind.Chip or ControlKind.Swatch or ControlKind.Pick or ControlKind.Button;

    /// Paints the whole panel (pxW x pxH pixels, `scale` pixels per unit) on a transparent background. `crisp`: drawn at 3x in bands
    /// and shrunk, as the window always does.
    public static void Draw(SKCanvas g, float scale, IReadOnlyList<Control> controls, float height, SettingsModel model, string? hover, string? pressed, int pxW, int pxH, bool crisp = false,
        float width = PanelLayout.Width, PreviewState? preview = null)
    {
        ArgumentNullException.ThrowIfNull(g);
        ArgumentNullException.ThrowIfNull(controls);
        ArgumentNullException.ThrowIfNull(model);
        if (crisp && !_inSupersample)
        {
            // The first band ends just under the preview, so the preview (the costly part) is painted once, not once per band it crosses.
            var first = controls.FirstOrDefault(c => c.Kind == ControlKind.Preview) is { } pv ? (int)Math.Ceiling((pv.Bounds.Bottom + 10) * scale) : Band;
            try
            {
                for (int top = 0, bottom; top < pxH; top = bottom)
                {
                    bottom = (int)Math.Min(pxH, Band == int.MaxValue ? pxH : top == 0 ? first : (long)top + Band);
                    if (pxH - bottom < 24) bottom = pxH;                 // no sliver of a last band
                    DrawBox(g, scale, controls, height, model, hover, pressed, pxW, pxH, width, preview, 0, top, pxW, bottom);
                }
            }
            finally { SkiaPainter.ReleaseBuffers(); }
            return;
        }
        g.Clear(SKColors.Transparent);
        var world = SKMatrix.CreateScale(scale, scale);
        if (_partOrigin is { } origin) world = SKMatrix.Concat(SKMatrix.CreateTranslation(-origin.X, -origin.Y), world);
        SkiaPainter.SetT(g, world);
        using (var shape = Round(0.5f, 0.5f, width - 1, height - 1, 22))
        {
            using var fill = Fill(Panel); g.DrawPath(shape, fill);
            using var edgeInk = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height), [new SKColor(255, 133, 70), new SKColor(238, 60, 104)], null, SKShaderTileMode.Repeat);
            using var edge = Pen(SKColors.Black, 1.35f); edge.Shader = edgeInk; g.DrawPath(shape, edge);
        }
        using var title = SkiaPainter.Fonts.Bold(17); using var label = SkiaPainter.Fonts.Semi(13.5f);
        using var value = SkiaPainter.Fonts.Bold(13.5f); using var small = SkiaPainter.Fonts.Semi(11.5f);
        using var seg = SkiaPainter.Fonts.Semi(12.5f); using var segOn = SkiaPainter.Fonts.Bold(12.5f);

        foreach (var c in controls)
        {
            var b = IsGroup(c) ? GroupArea(controls, c) : c.Bounds; var isHover = c.Id == hover;
            if (_partOrigin is not null && (b.Right < _partBox.X || b.X > _partBox.Right || b.Bottom < _partBox.Y || b.Y > _partBox.Bottom)) continue;
            switch (c.Kind)
            {
                case ControlKind.Title: Text(g, c.Label, title, White, R(b), Center); break;
                case ControlKind.Caption:
                    if (IsGroup(c)) GroupFrame(g, b, c.Label, label);
                    else Text(g, c.Label, small, Dim, R(b), Center);
                    break;
                case ControlKind.Slider:
                {
                    // in a group frame like every other setting: its name at the top left, the value at the top right, the line under them
                    GroupFrame(g, b, c.Label, label);
                    Text(g, model.Display(c), value, Accent, R(b.X, b.Y, b.W - 4, 20), Far);
                    var t = c.Track; var cy = t.Y + t.H / 2; var fraction = (float)((model.Number(c.Id) - c.Min) / (c.Max - c.Min)); var tx = t.X + fraction * t.W;
                    using (var back = Round(t.X - 9, cy - 3, t.W + 18, 6, 3)) { using var br = Fill(Track); g.DrawPath(back, br); }
                    using (var front = Round(t.X - 9, cy - 3, tx - t.X + 9, 6, 3)) { using var br = Fill(Accent); g.DrawPath(front, br); }
                    var r = c.Id == pressed ? 10f : isHover ? 9.5f : 8.5f;
                    using (var knob = Fill(White)) g.DrawOval(R(tx - r, cy - r, 2 * r, 2 * r), knob);
                    break;
                }
                case ControlKind.Segmented:
                {
                    Text(g, c.Label, label, White, R(b.X, b.Y, b.W, 20), Center);
                    var t = c.Track; using (var strip = Round(t.X, t.Y, t.W, t.H, t.H / 2)) { using var br = Fill(Soft); g.DrawPath(strip, br); }
                    var n = c.Options!.Length; var sw = t.W / n; var chosen = model.Index(c.Id);
                    for (var i = 0; i < n; i++)
                    {
                        var cell = R(t.X + i * sw, t.Y, sw, t.H);
                        if (i == chosen)
                        {
                            using var pill = Round(cell.Left + 3, cell.Top + 3, cell.Width - 6, cell.Height - 6, (cell.Height - 6) / 2);
                            using var face = Fill(Tint); g.DrawPath(pill, face);
                            using var halo = Pen(new SKColor(255, 103, 35, 62), 3.6f); g.DrawPath(pill, halo);
                            using var rim = Pen(new SKColor(255, 156, 74), 1.15f); g.DrawPath(pill, rim);
                        }
                        Text(g, c.Options[i], i == chosen ? segOn : seg, i == chosen ? White : new SKColor(0xC4, 0xC4, 0xCC), cell, Center);
                    }
                    break;
                }
                case ControlKind.Tiles:
                {
                    // One tile per choice with its picture, the chosen one with the glowing line, its name underneath.
                    GroupFrame(g, b, c.Label, label);
                    var behavior = c.Id is "idle" or "speed" or "position" or "interval";
                    var t = c.Track; var n = c.Options!.Length; var gap = c.Id is "under" or "show" ? 6f : 8f; var tw = (t.W - (n - 1) * gap) / n; var chosen = model.Index(c.Id); var ph = t.H - 20;
                    for (var i = 0; i < n; i++)
                    {
                        var x = t.X + i * (tw + gap); var on = i == chosen;
                        if (c.Id is "under" or "show")
                        {
                            // What is written by the gauges / what the rings count: a small gauge with its text.
                            using var tiny = SkiaPainter.Fonts.Bold(9.5f);
                            var grey = new SKColor(0xC4, 0xC4, 0xCC);
                            TileFrame(g, x + tw / 2, t.Y, tw, ph, on);
                            var used = c.Id == "show" && i == 1; var words = c.Id == "show" || i < 2; float pcy = t.Y + ph / 2, rx = words ? x + tw / 2 - 12.5f : x + tw / 2;     // the gauge and its text are centred in the cell as a pair
                            using (var track = Pen(Track, 3.4f)) g.DrawOval(R(rx - 7.5f, pcy - 7.5f, 15, 15), track);
                            using (var arc = Pen(on ? TintInk : grey, 3.4f, SKStrokeCap.Round)) g.DrawArc(R(rx - 7.5f, pcy - 7.5f, 15, 15), -90, used ? 97 : 263, false, arc);
                            if (words)
                            {
                                var tx = rx + 12; var numC = on ? White : grey;
                                if (c.Id == "under" && i == 0) { Text(g, "5h", tiny, grey, R(tx, pcy - 12, 30, 12), Near); Text(g, "73%", tiny, numC, R(tx, pcy - 1, 30, 12), Near); }
                                else Text(g, used ? "27%" : "73%", tiny, numC, R(tx, pcy - 6, 30, 12), Near);
                            }
                            TileName(g, c.Options[i], R(x - 4, t.Y + ph + 1, tw + 8, 19));
                            continue;
                        }
                        if (behavior)
                        {
                            // one tile per choice, as wide as a Position tile, its picture in the middle and its name under it
                            if (c.Id == "position") PlaceTile(g, i, on, x + tw / 2, t.Y, ph);
                            else { TileFrame(g, x + tw / 2, t.Y, Math.Min(tw, 48), ph, on); TileGlyph(g, c.Id, i, x + tw / 2, t.Y + ph / 2, ph); }
                            TileName(g, c.Options[i], R(x - 4, t.Y + ph + 1, tw + 8, 19));
                            continue;
                        }
                        using var tile = Round(x + 0.5f, t.Y + 0.5f, tw - 1, ph - 1, 10);
                        TileFrame(g, x + tw / 2, t.Y, tw, ph, on);
                        var st = g.Save(); g.ClipPath(tile, SKClipOperation.Intersect, false);
                        float cy = t.Y + ph / 2;
                        if (c.Id == "colors")
                        {
                            // the set's own colours as a row of dots
                            int[] set = i == 0 ? ProviderView.Palette : i == 1 ? ProviderView.SafePalette : [0xE86A3F, 0xB4B4BC, 0x8A8A92, 0xF2F2F2, 0xB4B4BC];
                            const int dots = 5; var step = Math.Min(17f, (tw - 16) / dots); var x0 = x + (tw - step * (dots - 1)) / 2;
                            for (var k = 0; k < dots; k++) { using var dot = Fill(new SKColor((byte)((set[k] >> 16) & 255), (byte)((set[k] >> 8) & 255), (byte)(set[k] & 255))); g.DrawOval(R(x0 + k * step - 5.5f, cy - 5.5f, 11, 11), dot); }
                        }
                        g.RestoreToCount(st);
                        TileName(g, c.Options[i], R(x - 4, t.Y + ph + 1, tw + 8, 19));
                    }
                    break;
                }
                case ControlKind.Add:
                {
                    // A provider that is off, waiting in the preview's corner: a dashed pill "+ Name". A click puts it back on the bar.
                    using var pill = Round(b.X + 0.5f, b.Y + 0.5f, b.W - 1, b.H - 1, (b.H - 1) / 2);
                    using (var br = Fill(isHover ? A(0x70, Accent) : new SKColor(0x10, 0x12, 0x18, 0xB0))) g.DrawPath(pill, br);
                    if (isHover) { using var line = Pen(Accent, 1.3f); g.DrawPath(pill, line); }
                    else DrawDashed(g, pill, new SKColor(255, 255, 255, 0xB0), 1.3f, RoundLast(g, b.W - 1, b.H - 1, (b.H - 1) / 2));
                    using (var plus = Pen(White, 2.2f, SKStrokeCap.Round)) { g.DrawLine(b.X + 9, b.Y + b.H / 2, b.X + 19, b.Y + b.H / 2, plus); g.DrawLine(b.X + 14, b.Y + b.H / 2 - 5, b.X + 14, b.Y + b.H / 2 + 5, plus); }
                    Text(g, c.Label, segOn, White, R(b.X + 24, b.Y, b.W - 28, b.H), Near);
                    break;
                }
                case ControlKind.IconToggle:
                {
                    // A yes/no setting as a tile with its name under it, like the tiles of a choice. On: the glowing line.
                    var ph = b.H - 20; var cx = b.X + b.W / 2;
                    TileFrame(g, cx, b.Y, Math.Min(b.W, 48), ph, model.Flag(c.Id), isHover);
                    TileGlyph(g, c.Id, 0, cx, b.Y + ph / 2, ph);
                    TileName(g, c.Label, R(b.X - 4, b.Y + ph + 1, b.W + 8, 19));
                    break;
                }
                case ControlKind.Chip:
                {
                    // A ring (or the bar outline) to show: its colour dot, its name, and the glowing line when it is on.
                    var on = model.Flag(c.Id);
                    TileFrame(g, b.X + b.W / 2, b.Y, b.W, b.H, on, isHover);
                    Text(g, c.Label, segOn, White, R(b.X + 16, b.Y, b.W - 20, b.H), Center);
                    break;
                }
                case ControlKind.Swatch:
                {
                    // The limit's colour, on the chip. Bigger under the pointer, to show it can be clicked.
                    var rgb = model.Tint(c.Id); var r = isHover ? 6.5f : 5f; var cx = b.X + 13; var cy = b.Y + b.H / 2;
                    using var dot = Fill(new SKColor((byte)((rgb >> 16) & 255), (byte)((rgb >> 8) & 255), (byte)(rgb & 255))); g.DrawOval(R(cx - r, cy - r, 2 * r, 2 * r), dot);
                    break;
                }
                case ControlKind.Pick:
                {
                    // One of the colours to choose from. The current one has a white ring; the one under the pointer grows.
                    var rgb = model.PickTint(c.Id); var r = isHover ? 10f : 8.5f; var cx = b.X + b.W / 2; var cy = b.Y + b.H / 2;
                    using var dot = Fill(new SKColor((byte)((rgb >> 16) & 255), (byte)((rgb >> 8) & 255), (byte)(rgb & 255))); g.DrawOval(R(cx - r, cy - r, 2 * r, 2 * r), dot);
                    if (model.IsPicked(c.Id)) { using var ring = Pen(White, 1.8f); g.DrawOval(R(cx - r - 3.2f, cy - r - 3.2f, 2 * r + 6.4f, 2 * r + 6.4f), ring); }
                    break;
                }
                case ControlKind.Button:
                {
                    if (c.Id is "refresh" or "reset")
                    {
                        // One-shot actions: a wide tile each, the picture over its name; the whole tile is clickable and lights up under the pointer.
                        TileFrame(g, b.X + b.W / 2, b.Y, b.W, b.H, isHover);
                        float cx = b.X + b.W / 2, cy = b.Y + 15.5f;
                        if (c.Id == "refresh") SkiaPainter.DrawRefreshIcon(g, new SKPoint(cx, cy), 7f, White);
                        else
                        {
                            // the bar going back to the middle of the right edge
                            using var ink = Pen(White, 1.6f, SKStrokeCap.Round, SKStrokeJoin.Round);
                            using var rim = Pen(new SKColor(0xC8, 0xC8, 0xCE, 0xD8), 1.3f); using var pane = Fill(new SKColor(0x2A, 0x2B, 0x31)); using var mark = Fill(Accent);
                            using (var screen = Round(cx - 14, cy - 8.5f, 28, 17, 3.5f)) { g.DrawPath(screen, pane); g.DrawPath(screen, rim); }
                            using (var pill = Round(cx + 7.5f, cy - 4.5f, 3.8f, 9, 1.9f)) g.DrawPath(pill, mark);
                            g.DrawLine(cx - 8.5f, cy, cx + 2.5f, cy, ink);
                            using var head = new SKPath(); head.AddPoly([new(cx - 0.5f, cy - 3), new(cx + 2.5f, cy), new(cx - 0.5f, cy + 3)], false); g.DrawPath(head, ink);
                        }
                        Text(g, c.Label, segOn, White, R(b.X, b.Y + 28, b.W, 16), Center);
                        break;
                    }
                    var offer = c.Id == "update";        // a newer version is out: the one pill in the accent colour
                    using (var pill = Round(b.X, b.Y, b.W, b.H, b.H / 2)) { using var br = Fill(offer ? (isHover ? new SKColor(0xF4, 0x7C, 0x52) : Accent) : isHover ? SoftHover : Soft); g.DrawPath(pill, br); }
                    Text(g, c.Label, seg, c.Id == "exit" ? Red : White, R(b), Center);
                    break;
                }
                case ControlKind.Preview:
                    DrawPreview(g, b, scale, preview);
                    break;
            }
        }
    }

    /// A small piece of desktop with the real bar drawn on it, at the edge it is docked to. On top of it: a capsule round each gauge's
    /// text (it can be dragged round the gauge) and a halo on the gauge under the pointer (it can be dragged to another place in the order).
    private static void DrawPreview(SKCanvas g, Area b, float scale, PreviewState? preview)
    {
        using var box = Round(b.X, b.Y, b.W, b.H, 16);
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(b.X, b.Y), new SKPoint(b.Right, b.Bottom), [new SKColor(0x30, 0x3A, 0x52), new SKColor(0x17, 0x1A, 0x24)], null, SKShaderTileMode.Repeat))
        using (var bg = Fill(SKColors.Black)) { bg.Shader = shader; g.DrawPath(box, bg); }
        var st = g.Save(); g.ClipPath(box, SKClipOperation.Intersect, false);
        // A taller box shows the middle of the picture, enlarged: stretching the whole of it over the box would pull the waves tall.
        var wave = Picture(ref _wave, "PreviewWave.jpg"); var tall = b.H / PanelLayout.PreviewH;
        var src = tall <= 1f ? SKRect.Create(0, 0, wave.Width, wave.Height) : SKRect.Create(wave.Width * (1 - 1 / tall) / 2, 0, wave.Width / tall, wave.Height);
        DrawPicture(g, wave, src, R(b), highQuality: false);
        if (preview is not null)
        {
            if (preview.Paint is not null) { preview.Hits = preview.Paint(g, b, scale, out var body); preview.Bar = body; }
            foreach (var h in preview.Hits)
            {
                var grabbed = preview.Grab is { } gr && gr.Id == h.Id; var hot = preview.Hot is { } ht && ht.Id == h.Id;
                var textOn = (grabbed && preview.Grab!.Value.Kind == "text") || (preview.Grab is null && hot && preview.Hot!.Value.Kind == "text");
                var ringOn = (grabbed && preview.Grab!.Value.Kind == "ring") || (preview.Grab is null && hot && preview.Hot!.Value.Kind == "ring");
                if (h.Text.W > 0)
                {
                    float cw = h.Text.W + 14, ch = h.Text.H + 6, cr = Math.Min(13, (h.Text.H + 6) / 2);
                    using var cap = Round(h.Text.X - 7, h.Text.Y - 3, cw, ch, cr);
                    if (textOn) { using var fill = Fill(A(46, Accent)); g.DrawPath(cap, fill); using var line = Pen(A(255, Accent), 1.6f); g.DrawPath(cap, line); }
                    else DrawDashed(g, cap, A(150, Accent), 1.1f, RoundLast(g, cw, ch, cr));
                }
                if (preview.Hits.Count > 1 && preview.Place is { } where && preview.Grab is null)
                {
                    // the x that takes this provider off the bar: red under the pointer
                    var (bx, by) = ProviderView.BadgeAt(h, where()); const float br = ProviderView.BadgeR; var hotX = hot && preview.Hot!.Value.Kind == "remove";
                    using (var disc = Fill(hotX ? Red : new SKColor(0x2A, 0x2C, 0x34, 0xF0))) g.DrawOval(R(bx - br, by - br, 2 * br, 2 * br), disc);
                    using (var rim = Pen(new SKColor(255, 255, 255, (byte)(hotX ? 255 : 0x90)), 1f)) g.DrawOval(R(bx - br, by - br, 2 * br, 2 * br), rim);
                    using var cross = Pen(White, 1.8f, SKStrokeCap.Round);
                    g.DrawLine(bx - 2.6f, by - 2.6f, bx + 2.6f, by + 2.6f, cross); g.DrawLine(bx - 2.6f, by + 2.6f, bx + 2.6f, by - 2.6f, cross);
                }
                if (ringOn)
                {
                    using var ring = Ellipse(h.Cx - h.R - 5, h.Cy - h.R - 5, 2 * h.R + 10, 2 * h.R + 10);
                    var k = DeviceScale(g); DrawDashed(g, ring, new SKColor(255, 255, 255, 230), 1.6f, LastChord((h.R + 5) * k) / k);
                }
            }
            if (preview.Bar.W > 0 && preview.Side is { } docked && preview.Grab is not { Kind: "text" or "ring" })
            {
                // the size handle: a dot on the middle of the bar's inner edge, with a groove along the way it moves
                var side = docked(); var (hx, hy) = ProviderView.HandleAt(preview.Bar, side); const float hr = ProviderView.HandleR;
                var on = preview.Grab is { Kind: "size" } || (preview.Grab is null && preview.Hot is { Kind: "size" });
                using (var disc = Fill(on ? Accent : new SKColor(0x2A, 0x2C, 0x34, 0xF0))) g.DrawOval(R(hx - hr, hy - hr, 2 * hr, 2 * hr), disc);
                using (var rim = Pen(new SKColor(255, 255, 255, (byte)(on ? 255 : 0x90)), 1f)) g.DrawOval(R(hx - hr, hy - hr, 2 * hr, 2 * hr), rim);
                using var groove = Pen(White, 1.8f, SKStrokeCap.Round);
                if (side.IsVertical()) g.DrawLine(hx - 3, hy, hx + 3, hy, groove); else g.DrawLine(hx, hy - 3, hx, hy + 3, groove);
            }
        }
        g.RestoreToCount(st);
        using (var edge = Pen(new SKColor(246, 72, 109), 1.35f)) g.DrawPath(box, edge);
    }
}
