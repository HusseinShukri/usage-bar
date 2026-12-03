using SkiaSharp;
using UsageBar.Core;

namespace UsageBar.Desktop.Painting;

/// Draws the docked bar with SkiaSharp. A line-by-line port of the GDI+ painter (src/UsageBar/Painter.cs): the same sizes, the same
/// shapes and the same maths; it gets sizes and data in, writes pixels, holds no state (apart from reusable work buffers).
/// Coordinates follow GDI+'s default pixel model (pixel centres on whole numbers): every drawing call goes through a half-pixel
/// offset so shapes land on the same pixels as on Windows.
public static unsafe partial class SkiaPainter
{
    [ThreadStatic] private static bool _inSupersample;

    public static readonly SKColor Low = new(0xFF, 0x4D, 0x4D);
    private static readonly SKColor Track = new(0x3C, 0x3C, 0x41);

    /// How the bar is dressed (see Painter.Look).
    public readonly record struct Look(float Opacity, bool Mono, bool Slim = false, float Peek = 1f, Side Side = Side.Right, bool Names = true, bool Numbers = true, bool Safe = false, int Outline = -1)
    {
        public static Look Default => new(1f, false, false);
    }

    /// The size and shape of the bar at one moment: body width, canvas (window) size, and how tall the body is.
    public readonly record struct Frame(float W, float CanvasW, float CanvasH, float Bb, float F, float G, float U);

    /// A strip on a top or bottom edge: depth into the screen, length along the edge (fillets included), canvas size, fillet size.
    public readonly record struct StripFrame(float D, float L, float CanvasLen, float CanvasDepth, float F, float U);

    /// Window size in pixels for the bar at expansion t on the look's side, and the full open length along the edge.
    public static (int W, int H, int Full) Canvas(Metrics m, float t, Look look)
    {
        static int Even(float size, int full) { var n = (int)Math.Ceiling(size); return ((full - n) & 1) == 0 ? n : n + 1; }
        if (look.Side.IsVertical())
        {
            var fr = m.At(t, look).FrameAt(t, look.Slim, look.Peek); var fullH = (int)Math.Ceiling(m.At(1f, look).Height);
            return ((int)Math.Ceiling(fr.CanvasW), Even(fr.CanvasH, fullH), fullH);
        }
        var sf = m.At(t, look).StripAt(t, look.Slim, look.Peek); var fullL = (int)Math.Ceiling(m.StripOpenL + 2 * m.StripEnd);
        return (Even(sf.CanvasLen, fullL), (int)Math.Ceiling(sf.CanvasDepth), fullL);
    }

    private static float ActionReveal(float t, Look look)
    {
        var pk = look.Slim ? look.Peek : 1f;
        var detail = pk < 1f ? (t - pk) / (1f - pk) : t;
        return look.Slim ? Math.Clamp((detail - 0.55f) / 0.45f, 0f, 1f) : Math.Clamp((t - 0.05f) / 0.7f, 0f, 1f);
    }

    private static SKPoint ActionCenter(SKPoint rest, float radius, float e, bool bottom = false) =>
        new(rest.X, rest.Y + (bottom ? 1 : -1) * (1 - e) * radius * 1.15f);

    private static SKPoint RefreshCenter(SKPoint gear, float scale, float e) => new(gear.X - 44 * scale * e, gear.Y);

    public enum BarAction { None, Settings, Refresh }

    /// Hit-test the same moving centres that are drawn, not their final resting points.
    public static BarAction ActionAt(Metrics m, float t, Look look, int pxW, int pxH, int x, int y)
    {
        var e = ActionReveal(t, look);
        if (e <= 0.5f) return BarAction.None;
        m = m.At(t, look);
        SKPoint gear, refresh;
        if (look.Side.IsVertical())
        {
            var fr = m.FrameAt(t, look.Slim, look.Peek);
            var c = ActionCenter(m.GearCenter(fr), m.GearRadius, e);
            SKPoint ToWindow(SKPoint p) => new(look.Side == Side.Left ? fr.W - p.X : p.X + pxW - fr.W, p.Y);
            gear = ToWindow(c); refresh = ToWindow(RefreshCenter(c, m.Scale, e));
        }
        else
        {
            var sf = m.StripAt(t, look.Slim, look.Peek);
            var yRest = look.Side == Side.Top ? sf.D + m.GearRadius * 0.55f : pxH - sf.D - m.GearRadius * 0.55f;
            gear = ActionCenter(new(pxW / 2f, yRest), m.GearRadius, e, look.Side == Side.Bottom);
            refresh = RefreshCenter(gear, m.Scale, e);
        }
        float Distance2(SKPoint p) => (x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y);
        var ds = Distance2(gear); var dr = Distance2(refresh);
        var radius = m.GearRadius * (0.25f + 0.75f * e) + 2 * m.Scale;
        return Math.Min(ds, dr) > radius * radius ? BarAction.None : dr < ds ? BarAction.Refresh : BarAction.Settings;
    }

    private static float Smooth(float e0, float e1, float x) { var k = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return k * k * (3 - 2 * k); }
    private static float Lerp(float a, float b, float k) => a + (b - a) * k;

    /// Sizes for one bar (identical maths to Painter.Metrics).
    public readonly record struct Metrics(float Scale, int Rows = 2, float RowU = 100f, bool Text = true, float CellU = 88f, float RowC = -1f, float StripU = -1f, float StripC = -1f, TextPlace Place = TextPlace.Below, bool Names = true, float RowU2 = -1f, float RowC2 = -1f, float NumW = 56f)
    {
        public static Metrics For(float scale, IReadOnlyList<ProviderUsage> rows, bool names = true, bool numbers = true, TextPlace place = TextPlace.Below, bool remaining = true, bool safe = false)
        {
            var numW = ProviderView.NumberRoom(rows, remaining, safe);
            var strip = ProviderView.StripUnits(rows, numbers, place, names);
            float Open(int i) => i < rows.Count ? ProviderView.RowUnits(rows[i], numbers, place, names) : 100f; float Closed(int i) => i < rows.Count ? ProviderView.ClosedRowUnits(rows[i], numbers, place, names) : 100f;
            return new(scale, Math.Clamp(rows.Count, 1, 2), Open(0), numbers, ProviderView.CellUnits(rows, names, numbers, place, numW), Closed(0), strip.Open, strip.Closed, place, names, Open(1), Closed(1), numW);
        }

        public Metrics At(float t, Look look)
        {
            if (RowC < 0 && StripC < 0 && RowC2 < 0) return this;
            var pk = look.Slim ? look.Peek : 1f;
            var k = look.Slim && pk < 1f ? Smooth(pk, 1f, t) : Smooth(0f, 1f, t);
            return this with { RowU = RowC < 0 ? RowU : Lerp(RowC, RowU, k), RowC = -1f, StripU = StripC < 0 ? StripU : Lerp(StripC, StripU, k), StripC = -1f,
                                RowU2 = RowC2 < 0 ? RowU2 : Lerp(RowC2, RowU2, k), RowC2 = -1f };
        }
        public float CollapsedW => CellU * Scale;
        public float ExpandedW => (CellU + 244) * Scale;
        public float Flare => 34 * Scale;
        public float RingTop => 44 * Scale;
        public float TailH => 40 * Scale;
        public float Pad => 12 * Scale;
        public float CornerR => 24 * Scale;
        public float RowH(int row) => (row >= 1 && RowU2 >= 0 ? RowU2 : RowU) * Scale;
        public float RowTop(int row) { var y = RingTop; for (var i = 0; i < row; i++) y += RowH(i); return y; }
        public float BodyBottom => RowTop(Rows) + 2 * Scale;
        public float GearRadius => 25 * Scale;
        public float GearY => BodyBottom + GearRadius * 0.55f;
        public float Height => Math.Max(GearY + GearRadius, BodyBottom + TailH) + 6 * Scale;
        public float SliverW => 8 * Scale;
        public float SliverBody => 66 * Scale;
        public float SliverFlare => 13 * Scale;
        public float HitW => 28 * Scale;

        public Frame FrameAt(float t, bool slim, float pk = 1f)
        {
            var tt = Math.Max(0, t);
            if (!slim) { var w = CollapsedW + (ExpandedW - CollapsedW) * tt; return new(w, w + Pad, Height, BodyBottom, Flare, TailH, 1f); }
            var s1 = pk >= 1f ? tt : Math.Min(1f, tt / pk);
            var u = Smooth(0f, 0.6f, s1);
            var w2 = pk >= 1f ? SliverW + (ExpandedW - SliverW) * s1
                   : tt <= pk ? SliverW + (CollapsedW - SliverW) * s1
                   : CollapsedW + (ExpandedW - CollapsedW) * ((tt - pk) / (1f - pk));
            var bb = Lerp(SliverBody, BodyBottom, u); var f = Lerp(SliverFlare, Flare, u); var g = Lerp(SliverFlare, TailH, u);
            var room = Lerp(g + 6 * Scale, Height - BodyBottom, u);
            return new(w2, Math.Max(w2 + Pad, HitW), bb + room, bb, f, g, u);
        }

        public float TextW => ExpandedW - CollapsedW - 30 * Scale;
        public float StripD => (StripU < 0 ? RowU + 8 : StripU) * Scale;
        public float StripEnd => 6 * Scale;
        public float StripClosedL => Rows * CollapsedW + 2 * Flare;
        public float StripOpenL => StripClosedL + Rows * (TextW + 14 * Scale);

        public StripFrame StripAt(float t, bool slim, float pk = 1f)
        {
            var tt = Math.Max(0, t); var gearRoom = GearRadius * 1.55f + 6 * Scale;
            if (!slim) { var l = StripClosedL + (StripOpenL - StripClosedL) * tt; return new(StripD, l, l + 2 * StripEnd, StripD + gearRoom, Flare, 1f); }
            var s1 = pk >= 1f ? tt : Math.Min(1f, tt / pk);
            var du = Smooth(0f, 0.6f, s1);
            var l2 = pk >= 1f ? SliverBody + (StripOpenL - SliverBody) * s1
                   : tt <= pk ? SliverBody + (StripClosedL - SliverBody) * s1
                   : StripClosedL + (StripOpenL - StripClosedL) * ((tt - pk) / (1f - pk));
            var d = Lerp(SliverW, StripD, du);
            return new(d, l2, l2 + 2 * StripEnd, Math.Max(d + Lerp(6 * Scale, gearRoom, du), HitW), Lerp(SliverFlare, Flare, du), du);
        }

        public SKPoint CellCenter(float width, int row) => new(width - CollapsedW / 2, RowTop(row) + RowH(row) / 2);
        public SKPoint RingAt(SKPoint cell, int lines) { var (dx, dy) = ProviderView.RingOffset(lines, Names, Text, Place, NumW); return new(cell.X + dx * Scale, cell.Y + dy * Scale); }
        public SKPoint GearCenter(Frame fr) => new(fr.W - CollapsedW - 3 * Scale + GearRadius, fr.Bb + GearRadius * 0.55f);
    }

    /// The liquid body (see Painter.Body). GDI+ AddArc/AddLine/AddBezier map to ArcTo (no forced move)/LineTo/CubicTo: each
    /// GDI+ figure part joins the previous one with a straight line, as ArcTo(forceMoveTo: false) and LineTo do.
    public static SKPath Body(Metrics m, Frame fr, float stretch, float e, float bulge = 0f, bool symmetric = false)
    {
        var w = fr.W; var bb = fr.Bb; var f = fr.F * (1 + stretch); var g = fr.G;
        var round = 1f + 1.4f * (1f - fr.U);
        var rc = Math.Max(1f, Math.Min(m.CornerR * round, Math.Min(w * 0.5f, (bb - f) * 0.5f)));
        var fx = Math.Max(1f, Math.Min(Math.Min(m.CollapsedW - rc, w - rc), f * 1.9f));
        var gx = symmetric ? fx : Math.Max(1f, Math.Min(22 * m.Scale, w - rc));
        var rb = symmetric ? rc : rc * (1 - Math.Clamp(e, 0f, 1f) * 0.45f);
        var p = new SKPath();
        p.ArcTo(R(w - 2 * fx, -f, 2 * fx, 2 * f), 0, 90, false);
        Line(p, w - fx, f, rc, f);
        p.ArcTo(R(0, f, 2 * rc, 2 * rc), 270, -90, false);
        if (Math.Abs(bulge) < 0.3f) Line(p, 0, f + rc, 0, bb - rb);
        else { var y0 = f + rc; var y1 = bb - rb; var k = (y1 - y0) * 0.33f; p.LineTo(0, y0); p.CubicTo(-bulge, y0 + k, -bulge, y1 - k, 0, y1); }
        if (rb > 0.5f) p.ArcTo(R(0, bb - 2 * rb, 2 * rb, 2 * rb), 180, -90, false);
        Line(p, rb, bb, w - gx, bb);
        p.ArcTo(R(w - 2 * gx, bb, 2 * gx, 2 * g), 270, 90, false);
        p.Close();
        return p;
    }

    /// GDI+ GraphicsPath.AddLine: joins the figure to the first point, then draws to the second.
    private static void Line(SKPath p, float x1, float y1, float x2, float y2) { p.LineTo(x1, y1); p.LineTo(x2, y2); }

    /// A GDI+ RectangleF (x, y, width, height) as an SKRect.
    private static SKRect R(float x, float y, float w, float h) => new(x, y, x + w, y + h);

    /// When set (only during a Draw that was given a probe), every gauge drawn adds where it and its text ended up (see Painter.Probe).
    [ThreadStatic] private static List<SmallHit>? _probe;

    /// Draws one frame into `target` (exactly Canvas(...) W x H, Bgra8888, premultiplied): clears it and paints the bar on a
    /// transparent background. `crisp`: draw at 3x and shrink with a high-quality filter (as the GDI+ version).
    /// `probe`: when given, every gauge drawn adds where it and its text ended up, in the target's pixels (the settings preview uses
    /// it, as Painter.Probe on Windows); the picture is the same with or without it.
    public static void Draw(SKBitmap target, Metrics m, float t, float stretch, IReadOnlyList<ProviderUsage> usage,
        bool showRemaining, DateTimeOffset now, IReadOnlyDictionary<string, string> forecasts, Look look, bool crisp = false, List<SmallHit>? probe = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.ColorType != SKColorType.Bgra8888 || target.AlphaType != SKAlphaType.Premul)
            throw new ArgumentException("The target must be Bgra8888, premultiplied.", nameof(target));
        var pxW = target.Width; var pxH = target.Height;
        m = m.At(t, look);
        if (crisp && !_inSupersample)
        {
            const int k = 3; var bw = pxW * k; var bh = pxH * k;
            try
            {
                using (var big = new SKBitmap(new SKImageInfo(bw, bh, SKColorType.Bgra8888, SKAlphaType.Premul)))
                {
                    _inSupersample = true;
                    var bigHits = probe is null ? null : new List<SmallHit>();
                    try { Draw(big, m with { Scale = m.Scale * k }, t, stretch, usage, showRemaining, now, forecasts, look, crisp: false, bigHits); }
                    finally { _inSupersample = false; }
                    // the 3x picture's positions, in the target's pixels
                    if (bigHits is not null)
                        foreach (var h in bigHits)
                            probe!.Add(new SmallHit(h.Id, h.Cx / k, h.Cy / k, h.R / k, h.Text.W <= 0 ? default : new Area(h.Text.X / k, h.Text.Y / k, h.Text.W / k, h.Text.H / k)));
                    Shrink3((uint*)big.GetPixels(), bw, bh, (uint*)target.GetPixels(), pxW, pxH);
                }
            }
            finally { ReleaseBuffers(); }
            target.NotifyPixelsChanged();
            if (look.Slim && t < 0.6f * look.Peek) HitFloor((uint*)target.GetPixels(), pxW, pxH, (int)Math.Ceiling(m.HitW), look.Side);
            return;
        }
        var was = _probe; _probe = probe;
        try { Paint(target, pxW, pxH, m, t, stretch, usage, showRemaining, now, forecasts, look); }
        finally { _probe = was; }
    }

    /// The body of Draw at the target's own size (no supersampling).
    private static void Paint(SKBitmap target, int pxW, int pxH, Metrics m, float t, float stretch, IReadOnlyList<ProviderUsage> usage,
        bool showRemaining, DateTimeOffset now, IReadOnlyDictionary<string, string> forecasts, Look look)
    {
        using var g = new SKCanvas(target);
        g.Clear(SKColors.Transparent);
        var bits = (uint*)target.GetPixels();
        var halo = new Halo((int)(Math.Clamp(1f - look.Opacity, 0f, 1f) * 215), 2.8f * m.Scale);
        if (!look.Side.IsVertical()) { DrawStrip(g, bits, pxW, pxH, m, t, stretch, usage, showRemaining, now, forecasts, look, halo); return; }
        var fr = m.FrameAt(t, look.Slim, look.Peek);
        var width = fr.W; var pk = look.Slim ? look.Peek : 1f;
        var p2 = pk < 1f ? (t - pk) / (1f - pk) : t;
        var left = look.Side == Side.Left;
        var shapeT = left ? new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1) : SKMatrix.CreateTranslation(pxW - width, 0);
        var contentT = left ? SKMatrix.Identity : SKMatrix.CreateTranslation(pxW - width, 0);
        SKPoint P(SKPoint c) => left ? new SKPoint(width - c.X, c.Y) : c;
        SetT(g, shapeT);
        var e = ActionReveal(t, look);
        var vel = stretch; var fillet = Math.Clamp(vel * 0.07f, -0.35f, 0.35f);
        var bulge = (vel > 0 ? Math.Min(vel * 1.8f, 9f) : Math.Max(vel * 1.1f, -4f)) * m.Scale * (look.Slim ? Smooth(0.05f * pk, 0.5f * pk, t) : 1f);
        using var shape = Body(m, fr, fillet, e, bulge);
        using (var fill = Fill(SKColors.Black)) g.DrawPath(shape, fill);
        var rest = m.GearCenter(fr);
        var gc = ActionCenter(rest, m.GearRadius, e);
        var gr = m.GearRadius * (0.25f + 0.75f * e);
        var refresh = RefreshCenter(gc, m.Scale, e);
        if (e > 0.02f)
        {
            using var black = Fill(SKColors.Black);
            g.DrawOval(R(gc.X - gr, gc.Y - gr, 2 * gr, 2 * gr), black);
            g.DrawOval(R(refresh.X - gr, refresh.Y - gr, 2 * gr, 2 * gr), black);
        }
        var bodyOpacity = look.Slim ? Lerp(Math.Max(look.Opacity, 0.4f), look.Opacity, fr.U) : look.Opacity;
        Liquify(bits, pxW, pxH, Math.Max(2, (int)Math.Round((look.Slim && fr.U < 1 ? 2.5f : 5f) * m.Scale)), bodyOpacity, look.Outline);
        if (look.Slim && t < 0.6f * look.Peek && !_inSupersample) HitFloor(bits, pxW, pxH, (int)Math.Ceiling(m.HitW), look.Side);
        var gloss = look.Opacity * (look.Slim ? Smooth(0.2f * pk, 0.7f * pk, t) : 1f);
        if (gloss > 0.05f && fr.W > 40 * m.Scale) DrawGloss(g, m, fr, shape, bulge, Math.Clamp(Math.Abs(vel) / 4f, 0f, 1f), gloss);
        SetT(g, contentT);
        void ClipToBody() { SetT(g, shapeT); g.ClipPath(shape, SKClipOperation.Intersect, false); SetT(g, contentT); }
        if (e > 0.5f)
        {
            var alpha = (int)(255 * Math.Clamp((e - 0.5f) / 0.5f, 0f, 1f));
            DrawGear(g, P(gc), 12.5f * m.Scale * e, m.Scale, alpha);
            DrawRefreshIcon(g, P(refresh), 9f * m.Scale * e, SKColors.White.WithAlpha((byte)alpha));
        }

        var group = look.Slim && (pk >= 1f || t <= pk);
        var cw = group ? (pk >= 1f ? m.ExpandedW : m.CollapsedW) : width;
        var hr = Math.Clamp((fr.Bb - fr.F) / (m.BodyBottom - m.Flare), 0f, 1f);
        var wr = group ? Math.Clamp(width / cw, 0f, 1f) : 1f;
        var (ringAlpha, textAlpha) = ContentAlpha(group, wr, t, p2, pk, look.Slim);
        if (ringAlpha <= 3) return;
        SKPoint Pc(SKPoint c) => left ? new SKPoint(cw - c.X, c.Y) : c;
        var mid = new SKPoint(left ? 0 : cw, (m.Flare + m.BodyBottom) / 2);

        void Content()
        {
            for (var row = 0; row < m.Rows && row < usage.Count; row++)
            {
                var u = usage[row];
                var accent = Brand(u.Id, look);
                var ring = m.RingAt(Pc(m.CellCenter(cw, row)), u.Shown.Count);
                var ra = ringAlpha; var ta = textAlpha; var textK = 1f; var kRow = 1f;
                SKMatrix? ringM = null;
                if (group) { (ra, ta, kRow, textK, var dm) = Drain(row, wr, pk, mid, ring, left ? -1f : 1f); ringM = dm; }
                if (ra > 3)
                {
                    var st = g.Save();
                    if (ringM is { } rm) g.Concat(in rm);
                    DrawRing(g, m, ring, u, accent, showRemaining, ra, ringM is null ? 1f : Smooth(0.82f, 0.99f, kRow), look, halo);
                    g.RestoreToCount(st);
                }
                if (ta <= 8) continue;
                var right = cw - m.CollapsedW - 8 * m.Scale;
                var layout = R(right - m.TextW, m.RowTop(row), m.TextW, m.RowH(row));
                var state = g.Save();
                if (!group)
                {
                    var visibleLeft = Math.Max(layout.Left, 18 * m.Scale);
                    ClipRect(g, R(left ? cw - (right + 4 * m.Scale) : visibleLeft, layout.Top, right - visibleLeft + 4 * m.Scale, layout.Height));
                }
                if (ringM is { } rm2) { g.Concat(in rm2); ScaleAbout(g, ring, Lerp(0.04f, 1f, textK)); }
                if (left) g.Translate(cw - 2 * layout.Left - layout.Width, 0);
                DrawDetails(g, m, layout, u, accent, showRemaining, now, ta, forecasts.GetValueOrDefault(u.Id), halo);
                g.RestoreToCount(state);
            }
        }

        var baseT = left ? SKMatrix.Identity : SKMatrix.CreateTranslation(pxW - cw, 0);
        if (!group) { SetT(g, baseT); Content(); return; }
        ClipToBody();
        var edgeX = left ? 0f : pxW; var midNow = (fr.F + fr.Bb) / 2;
        var sd = Math.Max(Math.Min(Math.Min(1f, width / m.CollapsedW), hr), 0.01f);
        var gm = SKMatrix.CreateTranslation(edgeX, midNow).PreConcat(SKMatrix.CreateScale(sd, sd)).PreConcat(SKMatrix.CreateTranslation(-edgeX, -mid.Y));
        SetT(g, baseT); Append(g, gm);
        Content();
    }

    private static (int Ring, int Text) ContentAlpha(bool group, float size, float t, float p2, float pk, bool slim)
    {
        if (group) { var ring = (int)(255 * Smooth(0.05f, 0.22f, size)); return (ring, pk >= 1f ? ring : 0); }
        return (slim ? (int)(255 * Smooth(0.5f * pk, 0.8f * pk, t)) : 255, slim ? (int)(255 * Smooth(0.6f, 1f, p2)) : (int)(255 * Math.Clamp((t - 0.35f) / 0.65f, 0, 1)));
    }

    /// One gauge of a draining bar (see Painter.Drain). Returns the alphas, the scales and the transform (GDI+ prepend order).
    private static (int Ring, int Text, float K, float TextK, SKMatrix M) Drain(int row, float size, float pk, SKPoint mid, SKPoint ring, float turn)
    {
        var stagger = 0.35f * row; var k = Math.Clamp(Smooth(0.1f, 0.62f, size) * (1 + stagger) - stagger, 0f, 1f); var textK = Smooth(0.4f, 0.97f, size);
        var ringM = SKMatrix.CreateTranslation(mid.X, mid.Y)
            .PreConcat(SKMatrix.CreateScale(Lerp(0.05f, 1f, k), Lerp(0.05f, 1f, k)))
            .PreConcat(SKMatrix.CreateTranslation(-mid.X, -mid.Y))
            .PreConcat(SKMatrix.CreateRotationDegrees(MathF.Pow(1 - k, 1.2f) * 300f * turn, ring.X, ring.Y));
        return ((int)(255 * Smooth(0.02f, 0.35f, k)), pk >= 1f ? (int)(255 * Smooth(0.03f, 0.5f, textK)) : 0, k, textK, ringM);
    }

    /// The bar on a top or bottom edge (see Painter.DrawStrip).
    private static void DrawStrip(SKCanvas g, uint* bits, int pxW, int pxH, Metrics m, float t, float vel, IReadOnlyList<ProviderUsage> usage,
        bool showRemaining, DateTimeOffset now, IReadOnlyDictionary<string, string> forecasts, Look look, Halo halo)
    {
        var sf = m.StripAt(t, look.Slim, look.Peek); var s = m.Scale;
        var top = look.Side == Side.Top; var pk = look.Slim ? look.Peek : 1f;
        var p2 = pk < 1f ? (t - pk) / (1f - pk) : t;
        var e = ActionReveal(t, look);
        var fr = new Frame(sf.D, 0, 0, sf.L - sf.F, sf.F, sf.F, sf.U);
        var bulge = (vel > 0 ? Math.Min(vel * 1.8f, 9f) : Math.Max(vel * 1.1f, -4f)) * s * (look.Slim ? Smooth(0.05f * pk, 0.5f * pk, t) : 1f);
        var x0 = (pxW - sf.L) / 2; var cx = pxW / 2f; var yBox = top ? 0f : pxH - sf.D;
        // GDI+ Matrix(0,-1,1,0,x0,D) / Matrix(0,1,1,0,x0,H-D): SKMatrix(scaleX=m11, skewX=m21, transX, skewY=m12, scaleY=m22, transY)
        var shapeT = top ? new SKMatrix(0, 1, x0, -1, 0, sf.D, 0, 0, 1) : new SKMatrix(0, 1, x0, 1, 0, pxH - sf.D, 0, 0, 1);
        using var shape = Body(m, fr, 0f, 0f, bulge, symmetric: true);
        SetT(g, shapeT);
        using (var fill = Fill(SKColors.Black)) g.DrawPath(shape, fill);
        SetT(g, SKMatrix.Identity);
        var restY = top ? sf.D + m.GearRadius * 0.55f : pxH - sf.D - m.GearRadius * 0.55f;
        var gc = ActionCenter(new(cx, restY), m.GearRadius, e, bottom: !top); var gr = m.GearRadius * (0.25f + 0.75f * e);
        var refresh = RefreshCenter(gc, m.Scale, e);
        if (e > 0.02f)
        {
            using var black = Fill(SKColors.Black);
            g.DrawOval(R(gc.X - gr, gc.Y - gr, 2 * gr, 2 * gr), black);
            g.DrawOval(R(refresh.X - gr, refresh.Y - gr, 2 * gr, 2 * gr), black);
        }
        var bodyOpacity = look.Slim ? Lerp(Math.Max(look.Opacity, 0.4f), look.Opacity, sf.U) : look.Opacity;
        Liquify(bits, pxW, pxH, Math.Max(2, (int)Math.Round((look.Slim && sf.U < 1 ? 2.5f : 5f) * s)), bodyOpacity, look.Outline);
        if (look.Slim && t < 0.6f * pk && !_inSupersample) HitFloor(bits, pxW, pxH, (int)Math.Ceiling(m.HitW), look.Side);
        var gloss = look.Opacity * (look.Slim ? Smooth(0.2f * pk, 0.7f * pk, t) : 1f);
        if (gloss > 0.05f && sf.D > 40 * s) { SetT(g, shapeT); DrawGloss(g, m, fr, shape, bulge, Math.Clamp(Math.Abs(vel) / 4f, 0f, 1f), gloss * 0.8f, lineOnly: true); SetT(g, SKMatrix.Identity); }
        if (e > 0.5f)
        {
            var alpha = (int)(255 * Math.Clamp((e - 0.5f) / 0.5f, 0f, 1f));
            DrawGear(g, gc, 12.5f * s * e, s, alpha);
            DrawRefreshIcon(g, refresh, 9f * s * e, SKColors.White.WithAlpha((byte)alpha));
        }

        var group = look.Slim && (pk >= 1f || t <= pk);
        var restL = group ? (pk >= 1f ? m.StripOpenL : m.StripClosedL) : sf.L;
        var restD = group ? m.StripD : sf.D;
        var clip = R(x0 + sf.F + 4 * s, yBox, Math.Max(0, sf.L - 2 * sf.F - 8 * s), sf.D);
        var lr = group ? Math.Clamp(clip.Width / (restL - 2 * m.Flare - 8 * s), 0f, 1f) : 1f;
        var dr = group ? Math.Clamp(sf.D / m.StripD, 0f, 1f) : 1f;
        var (ringAlpha, textAlpha) = ContentAlpha(group, lr, t, p2, pk, look.Slim);
        if (ringAlpha <= 3) return;

        void Content()
        {
            var yb = top ? 0f : pxH - restD; var mid = new SKPoint(cx, top ? 0f : pxH);
            var solo = m.Rows == 1;
            for (var i = 0; i < m.Rows && i < usage.Count; i++)
            {
                var u = usage[i];
                var accent = Brand(u.Id, look);
                var ringX = solo ? cx - (restL - 2 * m.Flare - m.CollapsedW) / 2 : cx + (i == 0 ? -1 : 1) * m.CollapsedW / 2;
                var ring = m.RingAt(new SKPoint(ringX, yb + restD / 2 + (m.Text && ProviderView.Sideways(m.Place) ? 0 : (top ? -1 : 1) * s)), u.Shown.Count);
                var ra = ringAlpha; var ta = textAlpha; var textK = 1f; var kRow = 1f;
                SKMatrix? ringM = null;
                if (group) { (ra, ta, kRow, textK, var dm) = Drain(i, lr, pk, mid, ring, i == 0 ? -1f : 1f); ringM = dm; }
                if (ra > 3)
                {
                    var st = g.Save();
                    if (!group) ClipRect(g, clip);
                    if (ringM is { } rm) g.Concat(in rm);
                    DrawRing(g, m, ring, u, accent, showRemaining, ra, ringM is null ? 1f : Smooth(0.82f, 0.99f, kRow), look, halo);
                    g.RestoreToCount(st);
                }
                if (ta <= 8) continue;
                var layout = R(solo ? ringX + m.CollapsedW / 2 + 8 * s : i == 0 ? cx - m.CollapsedW - 8 * s - m.TextW : cx + m.CollapsedW + 8 * s, yb + 4 * s, m.TextW, restD - 8 * s);
                var state = g.Save();
                if (!group) ClipRect(g, clip);
                if (ringM is { } rm2) { g.Concat(in rm2); ScaleAbout(g, ring, Lerp(0.04f, 1f, textK)); }
                DrawDetails(g, m, layout, u, accent, showRemaining, now, ta, forecasts.GetValueOrDefault(u.Id), halo);
                g.RestoreToCount(state);
            }
        }

        if (!group) { Content(); return; }
        ClipRect(g, clip);
        var edge = new SKPoint(cx, top ? 0f : pxH);
        var sd = Math.Max(Math.Min(Math.Min(1f, clip.Width / (m.Rows * m.CollapsedW)), dr), 0.01f);
        var gm = SKMatrix.CreateTranslation(edge.X, edge.Y).PreConcat(SKMatrix.CreateScale(sd, sd)).PreConcat(SKMatrix.CreateTranslation(-edge.X, -edge.Y));
        Append(g, gm);
        Content();
    }

    private static void ScaleAbout(SKCanvas g, SKPoint c, float k) { k = Math.Max(k, 0.01f); g.Translate(c.X, c.Y); g.Scale(k, k); g.Translate(-c.X, -c.Y); }

    // ---- transforms ---------------------------------------------------------------------------------------------------------------
    // GDI+ (PixelOffsetMode.None, its default) puts pixel centres on whole coordinates; Skia puts them on half coordinates. Every
    // transform set here is therefore applied after a half-pixel shift, so the same coordinates cover the same pixels.

    private static readonly SKMatrix PixelOffset = SKMatrix.CreateTranslation(0.5f, 0.5f);
    internal static readonly SKMatrix PixelOffsetInverse = SKMatrix.CreateTranslation(-0.5f, -0.5f);

    /// GDI+ `g.Transform = m`.
    internal static void SetT(SKCanvas g, SKMatrix m) => g.SetMatrix(SKMatrix.Concat(PixelOffset, m));

    /// GDI+ `g.MultiplyTransform(m, MatrixOrder.Append)`: m is applied after the current world transform.
    private static void Append(SKCanvas g, SKMatrix m)
    {
        var world = SKMatrix.Concat(PixelOffsetInverse, g.TotalMatrix);
        SetT(g, SKMatrix.Concat(m, world));
    }

    /// GDI+ `g.SetClip(RectangleF)` (no clip was set before at any call site, so intersecting is the same as replacing). GDI+ keeps a
    /// pixel whose centre (a whole coordinate) lies on or right of / below the rect's left / top edge and left of / above its right / bottom
    /// edge. With the half-pixel shift a whole-numbered edge lands exactly on Skia's rounding tie (x.5, rounded up), which would drop
    /// that column; nudging the rect by 1/64 unit resolves ties the GDI+ way and changes nothing else.
    internal static void ClipRect(SKCanvas g, SKRect r)
    {
        const float tie = 1f / 64;
        g.ClipRect(new SKRect(r.Left - tie, r.Top - tie, r.Right - tie, r.Bottom - tie), SKClipOperation.Intersect, false);
    }

    /// Windows lets the pointer through pixels whose alpha is exactly 0 (see Painter.HitFloor).
    private static void HitFloor(uint* px, int w, int h, int size, Side side)
    {
        var (x0, x1, y0, y1) = side switch
        {
            Side.Left => (0, Math.Min(w, size), 0, h), Side.Right => (Math.Max(0, w - size), w, 0, h),
            Side.Top => (0, w, 0, Math.Min(h, size)), _ => (0, w, Math.Max(0, h - size), h),
        };
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                ref var v = ref px[y * w + x];
                if ((v >> 24) == 0) v = 0x01000000;
            }
    }
}
