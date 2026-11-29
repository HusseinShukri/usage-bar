using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using UsageBar.Core;

namespace UsageBar;

/// Draws the bar. Gets sizes and data in, writes pixels, holds no state.
internal static unsafe class Painter
{
    [ThreadStatic] private static bool _inSupersample;

    public static readonly Color Low = Color.FromArgb(0xFF, 0x4D, 0x4D);
    private static readonly Color Track = Color.FromArgb(0x3C, 0x3C, 0x41);

    /// How the bar is dressed: how solid the black body is, whether rings use brand colors or plain white, and whether the idle bar
    /// is just a thin sliver on the screen edge (the gauges then grow out of it when the pointer arrives).
    /// `Peek` (slim mode only): 1 means the sliver grows straight into the details. Below 1 (for example 0.4) the bar first stops at the gauges
    /// (animation position = Peek) and only grows into the details when the position goes on to 1.
    /// `Outline`: the colour (0xRRGGBB) of a thin line round the black body, or -1 for none.
    public readonly record struct Look(float Opacity, bool Mono, bool Slim = false, float Peek = 1f, Side Side = Side.Right, bool Names = true, bool Numbers = true, bool Safe = false, int Outline = -1)
    {
        public static Look Default => new(1f, false, false);
    }

    /// The size and shape of the bar at one moment: body width, canvas (window) size, and how tall the body is.
    public readonly record struct Frame(float W, float CanvasW, float CanvasH, float Bb, float F, float G, float U);

    /// A strip on a top or bottom edge: depth into the screen, length along the edge (fillets included), canvas size, fillet size.
    public readonly record struct StripFrame(float D, float L, float CanvasLen, float CanvasDepth, float F, float U);

    /// Window size in pixels for the bar at expansion t on the look's side, and the full open length along the edge
    /// (the bar is positioned by the centre of that length, so it grows and shrinks around one point).
    public static (int W, int H, int Full) Canvas(Metrics m, float t, Look look)
    {
        // The size along the edge always differs from the full length by an even number of pixels. The window is centred on the full
        // length, so an odd difference would make its centre (and everything drawn in it) jump a pixel back and forth while it grows.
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

    private static PointF ActionCenter(PointF rest, float radius, float e, bool bottom = false) =>
        new(rest.X, rest.Y + (bottom ? 1 : -1) * (1 - e) * radius * 1.15f);

    private static PointF RefreshCenter(PointF gear, float scale, float e) => new(gear.X - 44 * scale * e, gear.Y);

    public enum BarAction { None, Settings, Refresh }

    /// Hit-test the same moving centres that are drawn, not their final resting points.
    public static BarAction ActionAt(Metrics m, float t, Look look, int pxW, int pxH, int x, int y)
    {
        var e = ActionReveal(t, look);
        if (e <= 0.5f) return BarAction.None;
        m = m.At(t, look);
        PointF gear, refresh;
        if (look.Side.IsVertical())
        {
            var fr = m.FrameAt(t, look.Slim, look.Peek);
            var c = ActionCenter(m.GearCenter(fr), m.GearRadius, e);
            PointF ToWindow(PointF p) => new(look.Side == Side.Left ? fr.W - p.X : p.X + pxW - fr.W, p.Y);
            gear = ToWindow(c); refresh = ToWindow(RefreshCenter(c, m.Scale, e));
        }
        else
        {
            var sf = m.StripAt(t, look.Slim, look.Peek);
            var yRest = look.Side == Side.Top ? sf.D + m.GearRadius * 0.55f : pxH - sf.D - m.GearRadius * 0.55f;
            gear = ActionCenter(new(pxW / 2f, yRest), m.GearRadius, e, look.Side == Side.Bottom);
            refresh = RefreshCenter(gear, m.Scale, e);
        }
        float Distance2(PointF p) => (x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y);
        var ds = Distance2(gear); var dr = Distance2(refresh);
        var radius = m.GearRadius * (0.25f + 0.75f * e) + 2 * m.Scale;
        return Math.Min(ds, dr) > radius * radius ? BarAction.None : dr < ds ? BarAction.Refresh : BarAction.Settings;
    }

    private static float Smooth(float e0, float e1, float x) { var k = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return k * k * (3 - 2 * k); }
    private static float Lerp(float a, float b, float k) => a + (b - a) * k;

    /// Sizes for one bar. `Rows` is how many providers are drawn (1 or 2) and `RowU` the height of one provider's row in design units;
    /// both come from the data (see ProviderView), everything else follows from them.
    public readonly record struct Metrics(float Scale, int Rows = 2, float RowU = 100f, bool Text = true, float CellU = 88f, float RowC = -1f, float StripU = -1f, float StripC = -1f, TextPlace Place = TextPlace.Below, bool Names = true, float RowU2 = -1f, float RowC2 = -1f, float NumW = 56f)
    {
        /// `text` false: nothing is written under the gauges (rings only), so they sit in the middle of their rows.
        /// `place`: where the names and numbers are written around each gauge.
        /// `remaining`, `safe`: as the numbers are written (what they count, and the "!" of the colour-blind mode); they set the room for numbers without names.
        public static Metrics For(float scale, IReadOnlyList<ProviderUsage> rows, bool names = true, bool numbers = true, TextPlace place = TextPlace.Below, bool remaining = true, bool safe = false)
        {
            var numW = ProviderView.NumberRoom(rows, remaining, safe);
            var strip = ProviderView.StripUnits(rows, numbers, place, names);
            // each provider's row has its own height (`RowU`/`RowC` the first, `RowU2`/`RowC2` the second), so the gap between them stays the same
            float Open(int i) => i < rows.Count ? ProviderView.RowUnits(rows[i], numbers, place, names) : 100f; float Closed(int i) => i < rows.Count ? ProviderView.ClosedRowUnits(rows[i], numbers, place, names) : 100f;
            return new(scale, Math.Clamp(rows.Count, 1, 2), Open(0), numbers, ProviderView.CellUnits(rows, names, numbers, place, numW), Closed(0), strip.Open, strip.Closed, place, names, Open(1), Closed(1), numW);
        }

        /// The sizes at one moment of the animation. `RowU` is the row height of the OPEN bar and `RowC` of the closed one (they differ when
        /// only rings are shown); this gives the height in between. Everything that draws or measures a frame uses the result; only the
        /// full-size length that the window is centred on comes from the open sizes.
        public Metrics At(float t, Look look)
        {
            if (RowC < 0 && StripC < 0 && RowC2 < 0) return this;
            var pk = look.Slim ? look.Peek : 1f;
            var k = look.Slim && pk < 1f ? Smooth(pk, 1f, t) : Smooth(0f, 1f, t);   // a peeked bar stays at the closed size until its details open
            return this with { RowU = RowC < 0 ? RowU : Lerp(RowC, RowU, k), RowC = -1f, StripU = StripC < 0 ? StripU : Lerp(StripC, StripU, k), StripC = -1f,
                                RowU2 = RowC2 < 0 ? RowU2 : Lerp(RowC2, RowU2, k), RowC2 = -1f };
        }
        public float CollapsedW => CellU * Scale;
        public float ExpandedW => (CellU + 244) * Scale;      // 244: room for label, number, "left", a gap, and the reset column
        public float Flare => 34 * Scale;            // height of the top fillet: the black fans out along the screen edge (wide and flat)
        public float RingTop => 44 * Scale;          // where the first gauge row starts
        public float TailH => 40 * Scale;            // bottom fillet (the tail that runs down the edge)
        public float Pad => 12 * Scale;              // transparent margin left of the body so the wall and corners are never clipped by the window
        public float CornerR => 24 * Scale;          // convex corners on the free (left) side
        /// Height of one provider's row and where it starts (rows can differ in height).
        public float RowH(int row) => (row >= 1 && RowU2 >= 0 ? RowU2 : RowU) * Scale;
        public float RowTop(int row) { var y = RingTop; for (var i = 0; i < row; i++) y += RowH(i); return y; }
        public float BodyBottom => RowTop(Rows) + 2 * Scale;
        public float GearRadius => 25 * Scale;
        public float GearY => BodyBottom + GearRadius * 0.55f;
        public float Height => Math.Max(GearY + GearRadius, BodyBottom + TailH) + 6 * Scale;
        public float SliverW => 8 * Scale;           // the idle sliver: how far it sticks out of the edge
        public float SliverBody => 66 * Scale;       // and how tall it is (fillets included)
        public float SliverFlare => 13 * Scale;
        public float HitW => 28 * Scale;             // invisible grab strip around the sliver, so it is easy to hit with the pointer

        /// Everything about the bar's shape at expansion t (0 closed, 1 open). In slim mode the closed bar is the sliver, and as it opens
        /// it grows taller first (so the gauges have room), then wider.
        public Frame FrameAt(float t, bool slim, float pk = 1f)
        {
            var tt = Math.Max(0, t);
            if (!slim) { var w = CollapsedW + (ExpandedW - CollapsedW) * tt; return new(w, w + Pad, Height, BodyBottom, Flare, TailH, 1f); }
            var s1 = pk >= 1f ? tt : Math.Min(1f, tt / pk);            // progress of the first stage: sliver to gauges, or to everything
            var u = Smooth(0f, 0.6f, s1);
            var w2 = pk >= 1f ? SliverW + (ExpandedW - SliverW) * s1
                   : tt <= pk ? SliverW + (CollapsedW - SliverW) * s1
                   : CollapsedW + (ExpandedW - CollapsedW) * ((tt - pk) / (1f - pk));
            var bb = Lerp(SliverBody, BodyBottom, u); var f = Lerp(SliverFlare, Flare, u); var g = Lerp(SliverFlare, TailH, u);
            var room = Lerp(g + 6 * Scale, Height - BodyBottom, u);
            return new(w2, Math.Max(w2 + Pad, HitW), bb + room, bb, f, g, u);
        }

        // ---- top and bottom edges: a strip. The two gauges sit in the middle and the details slide out to the left and right of them.
        public float TextW => ExpandedW - CollapsedW - 30 * Scale;      // width of one details block
        public float StripD => (StripU < 0 ? RowU + 8 : StripU) * Scale;                           // how far the strip reaches into the screen
        public float StripEnd => 6 * Scale;                              // transparent margin at both ends
        public float StripClosedL => Rows * CollapsedW + 2 * Flare;      // gauges only
        public float StripOpenL => StripClosedL + Rows * (TextW + 14 * Scale);   // one details block per provider

        /// The strip at expansion t. In slim mode the closed strip is the sliver; it first drops into the screen, then spreads along the edge.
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

        /// The gauge and the text under it sit in the middle of their row.
        /// The middle of a provider's cell in a side bar (canonical, right-edge coordinates): its gauge and text are centred on it.
        public PointF CellCenter(float width, int row) => new(width - CollapsedW / 2, RowTop(row) + RowH(row) / 2);
        /// The middle of the gauge, given the middle of its cell: the text takes the rest of the cell on the side it is placed.
        public PointF RingAt(PointF cell, int lines) { var (dx, dy) = ProviderView.RingOffset(lines, Names, Text, Place, NumW); return new(cell.X + dx * Scale, cell.Y + dy * Scale); }
        /// The gear disc hangs off the bottom-left of the bar (body coordinates).
        public PointF GearCenter(Frame fr) => new(fr.W - CollapsedW - 3 * Scale + GearRadius, fr.Bb + GearRadius * 0.55f);
    }

    /// The liquid body: an inverted (concave) fillet at the top sweeping out of the screen edge,
    /// a rounded convex corner into the straight left wall, a rounded bottom-left corner, and a smaller fillet at the bottom.
    public static GraphicsPath Body(Metrics m, Frame fr, float stretch, float e, float bulge = 0f, bool symmetric = false)
    {
        var w = fr.W; var bb = fr.Bb; var f = fr.F * (1 + stretch); var g = fr.G;
        var round = 1f + 1.4f * (1f - fr.U);                                 // slim growth: a bigger radius so the growing body reads as a drop, not a box
        var rc = Math.Max(1f, Math.Min(m.CornerR * round, Math.Min(w * 0.5f, (bb - f) * 0.5f)));
        var fx = Math.Max(1f, Math.Min(Math.Min(m.CollapsedW - rc, w - rc), f * 1.9f));   // fillet width: flat and wide, about twice its height, never wider than the bar
        var gx = symmetric ? fx : Math.Max(1f, Math.Min(22 * m.Scale, w - rc));   // a strip has the same fillet at both ends
        var rb = symmetric ? rc : rc * (1 - Math.Clamp(e, 0f, 1f) * 0.45f);                   // closed: a fully rounded bottom corner; as the gear emerges the wall flows into it
        var p = new GraphicsPath();
        p.AddArc(w - 2 * fx, -f, 2 * fx, 2 * f, 0, 90);                // concave fillet: edge (w,0) down-left to (w-fx, f)
        p.AddLine(w - fx, f, rc, f);                                     // short top face
        p.AddArc(0, f, 2 * rc, 2 * rc, 270, -90);                        // convex top-left corner into the wall
        if (Math.Abs(bulge) < 0.3f) p.AddLine(0, f + rc, 0, bb - rb);        // left wall
        else { var y0 = f + rc; var y1 = bb - rb; var k = (y1 - y0) * 0.33f; p.AddBezier(0, y0, -bulge, y0 + k, -bulge, y1 - k, 0, y1); }   // while moving the wall bows out (opening) or in (closing), like liquid dragged along
        if (rb > 0.5f) p.AddArc(0, bb - 2 * rb, 2 * rb, 2 * rb, 180, -90);   // convex bottom-left corner
        p.AddLine(rb, bb, w - gx, bb);                                   // bottom face
        p.AddArc(w - 2 * gx, bb, 2 * gx, 2 * g, 270, 90);                // concave fillet: tail runs down the edge to (w, bb+g)
        p.CloseFigure();
        return p;
    }

    public static void Draw(Graphics g, nint bits, int pxW, int pxH, Metrics m, float t, float stretch, IReadOnlyList<ProviderUsage> usage,
        bool showRemaining, DateTimeOffset now, IReadOnlyDictionary<string, string> forecasts, Look look, bool crisp = false)
    {
        m = m.At(t, look);
        if (crisp && !_inSupersample)
        {
            // Draw everything at 3x on a big surface, then shrink with a high-quality filter: every edge, text included, comes out smooth.
            const int k = 3; var bw = pxW * k; var bh = pxH * k;
            var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(bw * bh * 4);
            try
            {
                new Span<byte>((void*)memory, bw * bh * 4).Clear();
                using (var big = new Bitmap(bw, bh, bw * 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, memory))
                using (var bg = Graphics.FromImage(big))
                {
                    _inSupersample = true;
                    try { Draw(bg, memory, bw, bh, m with { Scale = m.Scale * k }, t, stretch, usage, showRemaining, now, forecasts, look, crisp: false); }
                    finally { _inSupersample = false; }
                    g.CompositingMode = CompositingMode.SourceCopy; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.Clear(Color.Transparent);
                    g.DrawImage(big, new Rectangle(0, 0, pxW, pxH), 0, 0, bw, bh, GraphicsUnit.Pixel);
                    g.CompositingMode = CompositingMode.SourceOver;
                }
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(memory); ReleaseBuffers(); }
            if (look.Slim && t < 0.6f * look.Peek) HitFloor(bits, pxW, pxH, (int)Math.Ceiling(m.HitW), look.Side);
            return;
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        TextPaint.HaloAlpha = (int)(Math.Clamp(1f - look.Opacity, 0f, 1f) * 215); TextPaint.HaloWidth = 2.8f * m.Scale;
        g.Clear(Color.Transparent);
        if (!look.Side.IsVertical()) { DrawStrip(g, bits, pxW, pxH, m, t, stretch, usage, showRemaining, now, forecasts, look); return; }
        var fr = m.FrameAt(t, look.Slim, look.Peek);
        var width = fr.W; var pk = look.Slim ? look.Peek : 1f;
        var p2 = pk < 1f ? (t - pk) / (1f - pk) : t;
        // Body coordinates: the canonical bar hugs the RIGHT edge. For the left edge the SHAPE is mirrored,
        // but rings, text and the gear are only moved to the mirrored position and are drawn the normal way round, so text never reads backwards.
        var left = look.Side == Side.Left;
        using var shapeT = left ? new Matrix(-1, 0, 0, 1, width, 0) : new Matrix(1, 0, 0, 1, pxW - width, 0);
        using var contentT = left ? new Matrix() : new Matrix(1, 0, 0, 1, pxW - width, 0);
        PointF P(PointF c) => left ? new PointF(width - c.X, c.Y) : c;     // canonical body point to content coordinates
        g.Transform = shapeT;
        var e = ActionReveal(t, look);
        // `stretch` is the speed of the animation (units per second). It makes the liquid lag: the top fillet stretches and the left wall bows.
        var vel = stretch; var fillet = Math.Clamp(vel * 0.07f, -0.35f, 0.35f);
        var bulge = (vel > 0 ? Math.Min(vel * 1.8f, 9f) : Math.Max(vel * 1.1f, -4f)) * m.Scale * (look.Slim ? Smooth(0.05f * pk, 0.5f * pk, t) : 1f);
        using var shape = Body(m, fr, fillet, e, bulge);
        using (var fill = new SolidBrush(Color.Black)) g.FillPath(fill, shape);
        var rest = m.GearCenter(fr);
        var gc = ActionCenter(rest, m.GearRadius, e);
        var gr = m.GearRadius * (0.25f + 0.75f * e);
        var refresh = RefreshCenter(gc, m.Scale, e);
        if (e > 0.02f)
        {
            g.FillEllipse(Brushes.Black, gc.X - gr, gc.Y - gr, 2 * gr, 2 * gr);
            g.FillEllipse(Brushes.Black, refresh.X - gr, refresh.Y - gr, 2 * gr, 2 * gr);
        }
        var bodyOpacity = look.Slim ? Lerp(Math.Max(look.Opacity, 0.4f), look.Opacity, fr.U) : look.Opacity;   // the idle sliver never fades below 40 percent, so the bar cannot vanish
        Liquify(bits, pxW, pxH, Math.Max(2, (int)Math.Round((look.Slim && fr.U < 1 ? 2.5f : 5f) * m.Scale)), bodyOpacity, look.Outline);   // blur + threshold: shapes that touch melt together
        if (look.Slim && t < 0.6f * look.Peek && !_inSupersample) HitFloor(bits, pxW, pxH, (int)Math.Ceiling(m.HitW), look.Side);
        var gloss = look.Opacity * (look.Slim ? Smooth(0.2f * pk, 0.7f * pk, t) : 1f);
        if (gloss > 0.05f && fr.W > 40 * m.Scale) DrawGloss(g, m, fr, shape, bulge, Math.Clamp(Math.Abs(vel) / 4f, 0f, 1f), gloss);
        // Everything from here is drawn with the normal (un-mirrored) transform. The clip to the body must be made while the shape transform is active.
        g.Transform = contentT;
        void ClipToBody() { g.Transform = shapeT; g.SetClip(shape, CombineMode.Replace); g.Transform = contentT; }
        if (e > 0.5f)
        {
            var alpha = (int)(255 * Math.Clamp((e - 0.5f) / 0.5f, 0f, 1f));
            DrawGear(g, P(gc), 12.5f * m.Scale * e, m.Scale, alpha);
            DrawRefreshIcon(g, P(refresh), 9f * m.Scale * e, Color.FromArgb(alpha, Color.White));
        }

        // Gauges and text. In slim mode they only appear once the bar is nearly open, so the idle sliver shows nothing.
        // While a slim bar closes, the content drains into the sliver: it stays tied to the size of the body the whole way, the details
        // shrink into their gauge, and each gauge turns about its own middle and goes in, the second after the first. Opening plays it backwards.
        var group = look.Slim && (pk >= 1f || t <= pk);                                    // not while a peeked bar opens its details: that is the plain drawer
        var cw = group ? (pk >= 1f ? m.ExpandedW : m.CollapsedW) : width;                 // the width the content is laid out for
        var hr = Math.Clamp((fr.Bb - fr.F) / (m.BodyBottom - m.Flare), 0f, 1f);           // how much of its full height the body has now
        var wr = group ? Math.Clamp(width / cw, 0f, 1f) : 1f;                               // and of its width
        var (ringAlpha, textAlpha) = ContentAlpha(group, wr, t, p2, pk, look.Slim);
        if (ringAlpha <= 3) return;
        PointF Pc(PointF c) => left ? new PointF(cw - c.X, c.Y) : c;                        // canonical point to layout coordinates (mirrored on the left edge)
        var mid = new PointF(left ? 0 : cw, (m.Flare + m.BodyBottom) / 2);                  // layout coordinates: the point on the edge the content is taken into

        void Content()
        {
            for (var row = 0; row < m.Rows && row < usage.Count; row++)
            {
                var u = usage[row];
                var accent = Brand(u.Id, look);
                var ring = m.RingAt(Pc(m.CellCenter(cw, row)), u.Shown.Count);   // the cell is mirrored on the left edge; the text place is not (left stays left)
                var ra = ringAlpha; var ta = textAlpha; var textK = 1f; var kRow = 1f;
                using var ringM = group ? new Matrix() : null;
                if (ringM is not null) (ra, ta, kRow, textK) = Drain(ringM, row, wr, pk, mid, ring, left ? -1f : 1f);
                if (ra > 3)
                {
                    var st = g.Save();
                    if (ringM is not null) g.MultiplyTransform(ringM);
                    DrawRing(g, m, ring, u, accent, showRemaining, ra, ringM is null ? 1f : Smooth(0.82f, 0.99f, kRow), look);
                    g.Restore(st);
                }
                if (ta <= 8) continue;
                // The text block has a fixed size and hangs off the gauges, so while a plain bar opens it slides in like a drawer
                // instead of re-wrapping; only the part that is inside the body so far is visible.
                var right = cw - m.CollapsedW - 8 * m.Scale;
                var layout = new RectangleF(right - m.TextW, m.RowTop(row), m.TextW, m.RowH(row));
                var state = g.Save();
                if (!group)
                {
                    var visibleLeft = Math.Max(layout.X, 18 * m.Scale);
                    g.SetClip(new RectangleF(left ? cw - (right + 4 * m.Scale) : visibleLeft, layout.Y, right - visibleLeft + 4 * m.Scale, layout.Height));
                }
                if (ringM is not null) { g.MultiplyTransform(ringM); ScaleAbout(g, ring, Lerp(0.04f, 1f, textK)); }
                if (left) g.TranslateTransform(cw - 2 * layout.X - layout.Width, 0);   // the block keeps its shape and is only moved to its mirrored place
                DrawDetails(g, m, layout, u, accent, showRemaining, now, ta, forecasts.GetValueOrDefault(u.Id));
                g.Restore(state);
            }
        }

        using var baseT = left ? new Matrix() : new Matrix(1, 0, 0, 1, pxW - cw, 0);        // layout coordinates to the canvas: the edge stays on the edge
        if (!group) { g.Transform = baseT; Content(); return; }
        ClipToBody();
        var edgeX = left ? 0f : pxW; var midNow = (fr.F + fr.Bb) / 2;                       // canvas: where that point on the edge is now
        // Scales the laid-out picture about the point on the edge, and moves that point to where the middle of the body is now.
        var sd = Math.Max(Math.Min(Math.Min(1f, width / m.CollapsedW), hr), 0.01f);        // never exactly 0: GDI+ refuses a transform that cannot be undone
        using var gm = new Matrix(); gm.Translate(edgeX, midNow); gm.Scale(sd, sd); gm.Translate(-edgeX, -mid.Y);
        g.Transform = baseT; g.MultiplyTransform(gm, MatrixOrder.Append);
        Content();
    }

    /// How solid the gauges and the text are: tied to how much of its full `size` (0 to 1) the body has while the content drains,
    /// otherwise to the animation.
    private static (int Ring, int Text) ContentAlpha(bool group, float size, float t, float p2, float pk, bool slim)
    {
        if (group) { var ring = (int)(255 * Smooth(0.05f, 0.22f, size)); return (ring, pk >= 1f ? ring : 0); }
        return (slim ? (int)(255 * Smooth(0.5f * pk, 0.8f * pk, t)) : 255, slim ? (int)(255 * Smooth(0.6f, 1f, p2)) : (int)(255 * Math.Clamp((t - 0.35f) / 0.65f, 0, 1)));
    }

    /// One gauge of a draining bar (`row`: which one; `size`: how much of its full size the body has, 0 to 1): the details shrink into
    /// the gauge first, then the gauge turns about its own middle (`turn`: which way) while it is drawn to the point `mid` on the edge,
    /// the second gauge a moment after the first. Fills `ringM`; gives the gauge's and the text's alpha and both scales.
    private static (int Ring, int Text, float K, float TextK) Drain(Matrix ringM, int row, float size, float pk, PointF mid, PointF ring, float turn)
    {
        var stagger = 0.35f * row; var k = Math.Clamp(Smooth(0.1f, 0.62f, size) * (1 + stagger) - stagger, 0f, 1f); var textK = Smooth(0.4f, 0.97f, size);
        ringM.Translate(mid.X, mid.Y); ringM.Scale(Lerp(0.05f, 1f, k), Lerp(0.05f, 1f, k)); ringM.Translate(-mid.X, -mid.Y);
        ringM.RotateAt(MathF.Pow(1 - k, 1.2f) * 300f * turn, ring);
        return ((int)(255 * Smooth(0.02f, 0.35f, k)), pk >= 1f ? (int)(255 * Smooth(0.03f, 0.5f, textK)) : 0, k, textK);
    }

    /// The bar on a top or bottom edge. The body is the same liquid shape turned on its side with equal fillets at both ends; the content has
    /// its own layout: the two gauges in the middle, each provider's details sliding out on its own side, the gear hanging from the middle.
    private static void DrawStrip(Graphics g, nint bits, int pxW, int pxH, Metrics m, float t, float vel, IReadOnlyList<ProviderUsage> usage,
        bool showRemaining, DateTimeOffset now, IReadOnlyDictionary<string, string> forecasts, Look look)
    {
        var sf = m.StripAt(t, look.Slim, look.Peek); var s = m.Scale;
        var top = look.Side == Side.Top; var pk = look.Slim ? look.Peek : 1f;
        var p2 = pk < 1f ? (t - pk) / (1f - pk) : t;
        var e = ActionReveal(t, look);
        var fr = new Frame(sf.D, 0, 0, sf.L - sf.F, sf.F, sf.F, sf.U);
        var bulge = (vel > 0 ? Math.Min(vel * 1.8f, 9f) : Math.Max(vel * 1.1f, -4f)) * s * (look.Slim ? Smooth(0.05f * pk, 0.5f * pk, t) : 1f);
        var x0 = (pxW - sf.L) / 2; var cx = pxW / 2f; var yBox = top ? 0f : pxH - sf.D;   // centred in the canvas, so the middle never moves while the strip grows
        // Shape coordinates (x from the free wall to the edge, y along the edge) turned so the edge is the top or the bottom of the canvas.
        using var shapeT = top ? new Matrix(0, -1, 1, 0, x0, sf.D) : new Matrix(0, 1, 1, 0, x0, pxH - sf.D);
        using var shape = Body(m, fr, 0f, 0f, bulge, symmetric: true);
        g.Transform = shapeT;
        using (var fill = new SolidBrush(Color.Black)) g.FillPath(fill, shape);
        g.ResetTransform();
        var restY = top ? sf.D + m.GearRadius * 0.55f : pxH - sf.D - m.GearRadius * 0.55f;
        var gc = ActionCenter(new(cx, restY), m.GearRadius, e, bottom: !top); var gr = m.GearRadius * (0.25f + 0.75f * e);
        var refresh = RefreshCenter(gc, m.Scale, e);
        if (e > 0.02f)
        {
            g.FillEllipse(Brushes.Black, gc.X - gr, gc.Y - gr, 2 * gr, 2 * gr);
            g.FillEllipse(Brushes.Black, refresh.X - gr, refresh.Y - gr, 2 * gr, 2 * gr);
        }
        var bodyOpacity = look.Slim ? Lerp(Math.Max(look.Opacity, 0.4f), look.Opacity, sf.U) : look.Opacity;
        Liquify(bits, pxW, pxH, Math.Max(2, (int)Math.Round((look.Slim && sf.U < 1 ? 2.5f : 5f) * s)), bodyOpacity, look.Outline);
        if (look.Slim && t < 0.6f * pk && !_inSupersample) HitFloor(bits, pxW, pxH, (int)Math.Ceiling(m.HitW), look.Side);
        var gloss = look.Opacity * (look.Slim ? Smooth(0.2f * pk, 0.7f * pk, t) : 1f);
        if (gloss > 0.05f && sf.D > 40 * s) { g.Transform = shapeT; DrawGloss(g, m, fr, shape, bulge, Math.Clamp(Math.Abs(vel) / 4f, 0f, 1f), gloss * 0.8f, lineOnly: true); g.ResetTransform(); }
        if (e > 0.5f)
        {
            var alpha = (int)(255 * Math.Clamp((e - 0.5f) / 0.5f, 0f, 1f));
            DrawGear(g, gc, 12.5f * s * e, s, alpha);
            DrawRefreshIcon(g, refresh, 9f * s * e, Color.FromArgb(alpha, Color.White));
        }

        var group = look.Slim && (pk >= 1f || t <= pk);                                     // the content drains into the sliver with the body (see Draw)
        var restL = group ? (pk >= 1f ? m.StripOpenL : m.StripClosedL) : sf.L;             // the size the content is laid out for
        var restD = group ? m.StripD : sf.D;
        var clip = new RectangleF(x0 + sf.F + 4 * s, yBox, Math.Max(0, sf.L - 2 * sf.F - 8 * s), sf.D);   // content only shows inside the straight part of the body
        var lr = group ? Math.Clamp(clip.Width / (restL - 2 * m.Flare - 8 * s), 0f, 1f) : 1f;               // how much of its full length the body has now
        var dr = group ? Math.Clamp(sf.D / m.StripD, 0f, 1f) : 1f;                                          // and of its depth
        var (ringAlpha, textAlpha) = ContentAlpha(group, lr, t, p2, pk, look.Slim);
        if (ringAlpha <= 3) return;

        // Draws the laid-out content around the middle of the canvas.
        void Content()
        {
            var yb = top ? 0f : pxH - restD; var mid = new PointF(cx, top ? 0f : pxH);
            var solo = m.Rows == 1;   // one provider: the gauge at the start of the strip, its details after it; the body stays centred
            for (var i = 0; i < m.Rows && i < usage.Count; i++)
            {
                var u = usage[i];
                var accent = Brand(u.Id, look);
                var ringX = solo ? cx - (restL - 2 * m.Flare - m.CollapsedW) / 2 : cx + (i == 0 ? -1 : 1) * m.CollapsedW / 2;
                // in the middle of the strip's depth, like the gauges of a side bar in its width
                var ring = m.RingAt(new PointF(ringX, yb + restD / 2 + (m.Text && ProviderView.Sideways(m.Place) ? 0 : (top ? -1 : 1) * s)), u.Shown.Count);
                var ra = ringAlpha; var ta = textAlpha; var textK = 1f; var kRow = 1f;
                using var ringM = group ? new Matrix() : null;
                if (ringM is not null) (ra, ta, kRow, textK) = Drain(ringM, i, lr, pk, mid, ring, i == 0 ? -1f : 1f);
                if (ra > 3)
                {
                    var st = g.Save();
                    if (!group) g.SetClip(clip);
                    if (ringM is not null) g.MultiplyTransform(ringM);
                    DrawRing(g, m, ring, u, accent, showRemaining, ra, ringM is null ? 1f : Smooth(0.82f, 0.99f, kRow), look);
                    g.Restore(st);
                }
                if (ta <= 8) continue;
                var layout = new RectangleF(solo ? ringX + m.CollapsedW / 2 + 8 * s : i == 0 ? cx - m.CollapsedW - 8 * s - m.TextW : cx + m.CollapsedW + 8 * s, yb + 4 * s, m.TextW, restD - 8 * s);
                var state = g.Save();
                if (!group) g.SetClip(clip);
                if (ringM is not null) { g.MultiplyTransform(ringM); ScaleAbout(g, ring, Lerp(0.04f, 1f, textK)); }
                DrawDetails(g, m, layout, u, accent, showRemaining, now, ta, forecasts.GetValueOrDefault(u.Id));
                g.Restore(state);
            }
        }

        if (!group) { Content(); return; }
        g.SetClip(clip);
        var edge = new PointF(cx, top ? 0f : pxH);
        var sd = Math.Max(Math.Min(Math.Min(1f, clip.Width / (m.Rows * m.CollapsedW)), dr), 0.01f);   // never exactly 0: GDI+ refuses a transform that cannot be undone
        using var gm = new Matrix(); gm.Translate(edge.X, edge.Y); gm.Scale(sd, sd); gm.Translate(-edge.X, -edge.Y);
        g.MultiplyTransform(gm, MatrixOrder.Append);
        Content();
    }

    private static void ScaleAbout(Graphics g, PointF c, float k) { k = Math.Max(k, 0.01f); g.TranslateTransform(c.X, c.Y); g.ScaleTransform(k, k); g.TranslateTransform(-c.X, -c.Y); }

    // ---- the bar as a free drop of liquid ---------------------------------------------------------------------------------------------

    /// What the drop is doing: its speed (pixels per second, for the stretch), and a splash in progress (0 to 1 against `Wall`, or below 0 for none).
    public readonly record struct DropState(float Vx, float Vy, float Splash, Side Wall, bool SlimEnd);

    public static int DropCanvas(float scale) => (int)Math.Ceiling(230 * scale);
    public static float DropRadius(float scale) => 30 * scale;

    private static readonly float[] SprayAngle = [-72, -50, -31, -12, 9, 27, 46, 68], SprayReach = [0.55f, 1f, 0.7f, 0.9f, 0.62f, 1f, 0.78f, 0.5f], SpraySize = [0.2f, 0.27f, 0.17f, 0.3f, 0.22f, 0.25f, 0.19f, 0.16f];

    /// Draws the drop in the middle of a square canvas: a glossy black bead with the two gauges as rings. Thrown, it stretches along its
    /// path and trails a tail; hitting a wall it flattens, sprays droplets that fall back, and ends as the shape the docked bar starts from.
    public static void DrawDrop(Graphics g, nint bits, int px, float scale, IReadOnlyList<ProviderUsage> usage, bool showRemaining, Look look, DropState d, bool crisp = false)
    {
        if (crisp && !_inSupersample)
        {
            const int k = 3; var big = px * k;
            var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(big * big * 4);
            try
            {
                new Span<byte>((void*)memory, big * big * 4).Clear();
                using var bmp = new Bitmap(big, big, big * 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, memory);
                using (var bg = Graphics.FromImage(bmp))
                {
                    _inSupersample = true;
                    try { DrawDrop(bg, memory, big, scale * k, usage, showRemaining, look, d, crisp: false); } finally { _inSupersample = false; }
                }
                g.CompositingMode = CompositingMode.SourceCopy; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent); g.DrawImage(bmp, new Rectangle(0, 0, px, px), 0, 0, big, big, GraphicsUnit.Pixel);
                g.CompositingMode = CompositingMode.SourceOver;
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(memory); ReleaseBuffers(); }
            return;
        }
        g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
        var c = new PointF(px / 2f, px / 2f); var r = DropRadius(scale);
        var speed = MathF.Sqrt(d.Vx * d.Vx + d.Vy * d.Vy);
        var splash = d.Splash >= 0; var sp = Math.Clamp(d.Splash, 0f, 1f);
        var contentAlpha = 1f;
        using (var black = new SolidBrush(Color.Black))
        {
            if (!splash)
            {
                // Flying: longer along the path, thinner across it, with two smaller beads trailing behind that the liquid filter melts into a tail.
                var k = 1f + Math.Min(speed / 3500f, 0.55f); var angle = speed > 1 ? MathF.Atan2(d.Vy, d.Vx) * 180f / MathF.PI : 0f;
                var st = g.Save(); g.TranslateTransform(c.X, c.Y); g.RotateTransform(angle);
                g.FillEllipse(black, -r * k, -r / MathF.Sqrt(k), 2 * r * k, 2 * r / MathF.Sqrt(k));
                var tail = Math.Clamp((speed - 250f) / 1500f, 0f, 1f);
                if (tail > 0.02f)
                {
                    var r1 = r * 0.6f * tail; g.FillEllipse(black, -r * k * 1.15f - r1, -r1, 2 * r1, 2 * r1);
                    var r2 = r * 0.34f * tail; g.FillEllipse(black, -r * k * 1.15f - r * 0.95f * tail - r2, -r2, 2 * r2, 2 * r2);
                }
                g.Restore(st);
            }
            else
            {
                // Against the wall: n points back into the screen, tg runs along the wall. The bead slides onto the wall line and flattens.
                var n = d.Wall switch { Side.Left => new PointF(1, 0), Side.Right => new PointF(-1, 0), Side.Top => new PointF(0, 1), _ => new PointF(0, -1) };
                var tg = new PointF(-n.Y, n.X);
                var hit = Smooth(0f, 0.3f, sp); var settle = Smooth(0.45f, 1f, sp);
                var (aEnd, bEnd) = d.SlimEnd ? (33 * scale, 9 * scale) : (95 * scale, 66 * scale);
                var a = Lerp(Lerp(r, r * 2.1f, hit), aEnd, settle); var b = Lerp(Lerp(r, r * 0.55f, hit), bEnd, settle);
                var wall = new PointF(c.X - n.X * r, c.Y - n.Y * r);
                var bead = new PointF(c.X - n.X * r * hit, c.Y - n.Y * r * hit);
                var st = g.Save(); g.TranslateTransform(bead.X, bead.Y); g.RotateTransform(MathF.Atan2(tg.Y, tg.X) * 180f / MathF.PI);
                g.FillEllipse(black, -a, -b, 2 * a, 2 * b);
                g.Restore(st);
                var outward = MathF.Pow(MathF.Sin(MathF.PI * Math.Min(1f, sp / 0.8f)), 0.8f); var shrink = 1f - Smooth(0.5f, 0.85f, sp);
                for (var i = 0; i < SprayAngle.Length; i++)
                {
                    var th = SprayAngle[i] * MathF.PI / 180f; var dist = r * (1.5f + 1.6f * SprayReach[i]) * outward; var rr = r * SpraySize[i] * shrink;
                    if (rr < 0.4f) continue;
                    var x = wall.X + (n.X * MathF.Cos(th) + tg.X * MathF.Sin(th)) * dist; var y = wall.Y + (n.Y * MathF.Cos(th) + tg.Y * MathF.Sin(th)) * dist;
                    g.FillEllipse(black, x - rr, y - rr, 2 * rr, 2 * rr);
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
        Liquify(bits, px, box0, box0, boxN, boxN, blur, Math.Max(look.Opacity, 0.35f), look.Outline);   // never fully see-through: a free drop must stay findable
        if (contentAlpha < 0.03f) return;
        int A(int alpha) => (int)(alpha * contentAlpha);

        // The two gauges as rings around the middle: outer = first provider, inner = second.
        var stroke = r * 0.15f;
        for (var i = 0; i < Math.Clamp(usage.Count, 1, 2); i++)
        {
            var rad = r * (0.66f - 0.27f * i); var rect = new RectangleF(c.X - rad, c.Y - rad, 2 * rad, 2 * rad);
            using (var track = new Pen(Color.FromArgb(A(255), Track), stroke)) g.DrawEllipse(track, rect);
            if (i >= usage.Count || usage[i].Primary is not { } p) continue;
            var fraction = (showRemaining ? p.Remaining : p.Used) / 100.0; if (fraction <= 0.004) continue;
            var color = p.Remaining < 15 ? Low : look.Mono ? (i == 0 ? Color.FromArgb(0xF2, 0xF2, 0xF2) : Color.FromArgb(0xB4, 0xB4, 0xBC)) : Brand(usage[i].Id, look);
            using var pen = new Pen(Color.FromArgb(A(255), color), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(pen, rect, -90, (float)Math.Min(359.9, 360 * fraction));
        }
        // Gloss, lit from the top left: a bright rim, a soft glint and a faint reflected rim opposite, like a bead of liquid metal.
        using (var rim = new Pen(Color.FromArgb(A(170), 255, 255, 255), 1.8f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(rim, c.X - r + 3.4f * scale, c.Y - r + 3.4f * scale, 2 * (r - 3.4f * scale), 2 * (r - 3.4f * scale), 196, 78);
        using (var back = new Pen(Color.FromArgb(A(60), 200, 215, 255), 1.4f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(back, c.X - r + 3.4f * scale, c.Y - r + 3.4f * scale, 2 * (r - 3.4f * scale), 2 * (r - 3.4f * scale), 22, 62);
        var gs = g.Save(); g.TranslateTransform(c.X - r * 0.36f, c.Y - r * 0.5f); g.RotateTransform(-38);
        using (var glint = new SolidBrush(Color.FromArgb(A(120), 255, 255, 255))) g.FillEllipse(glint, -r * 0.2f, -r * 0.075f, r * 0.4f, r * 0.15f);
        g.Restore(gs);
    }

    /// Windows lets the pointer through pixels whose alpha is exactly 0. Give the empty strip along the edge alpha 1 (invisible)
    /// so the thin sliver can be found and hovered.
    private static void HitFloor(nint bits, int w, int h, int size, Side side)
    {
        var px = (uint*)bits;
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

    /// Blur the alpha channel and threshold it: shapes that touch merge with a smooth neck, like liquid.
    private static void Liquify(nint bits, int w, int h, int radius, float opacity, int outline) => Liquify(bits, w, 0, 0, w, h, radius, opacity, outline);

    /// The same for one box of the picture only (`stride`: the picture's width). Whatever was drawn must lie inside the box with
    /// twice the radius to spare; then the result is the same as for the whole picture, at the cost of the box alone.
    /// `outline`: the colour of a line round the shape (0xRRGGBB), or -1. It is taken from the blurred shape itself, where that
    /// falls off at the rim: no second picture, no second blur. Only the rim's pixels cost anything; the inside stays plain black.
    private static void Liquify(nint bits, int stride, int x0, int y0, int w, int h, int radius, float opacity, int outline)
    {
        var px = (uint*)bits;
        var n = w * h;
        if (_room < n)      // reused between frames: nothing is allocated while animating
        {
            ReleaseBuffers();
            var room = n + n / 2;        // with room to spare: the canvas grows a little every frame while the bar opens
            _a = (float*)Native.VirtualAlloc(0, (nuint)room * sizeof(float), 0x3000 /* MEM_COMMIT | MEM_RESERVE */, 4 /* PAGE_READWRITE */);
            _tmp = (float*)Native.VirtualAlloc(0, (nuint)room * sizeof(float), 0x3000, 4);
            if (_a == null || _tmp == null) { ReleaseBuffers(); throw new OutOfMemoryException(); }
            _room = room;
        }
        var a = _a; var tmp = _tmp;
        for (var y = 0; y < h; y++) { var row = px + (y0 + y) * stride + x0; var to = a + y * w; for (var x = 0; x < w; x++) to[x] = (row[x] >> 24) / 255f; }
        for (var pass = 0; pass < 2; pass++) { Box(a, tmp, w, h, radius, true); Box(tmp, a, w, h, radius, false); }
        float lineR = outline >> 16 & 255, lineG = outline >> 8 & 255, lineB = outline & 255, perW = 1f / w;
        for (var y = 0; y < h; y++)
        {
            var row = px + (y0 + y) * stride + x0; var from = a + y * w;
            uint full = (uint)Math.Max(1f, opacity * 255 + .5f), flat = full << 24;
            float light = 1f - (float)y / h;          // the rim catches a little white light near the top
            for (var i = 0; i < w; i++)
            {
                if (from[i] >= .79f) { row[i] = flat; continue; }
                if (from[i] <= .40f) { row[i] = 0; continue; }
                var x = Math.Clamp((from[i] - 0.40f) / 0.20f, 0f, 1f);
                var smooth = x * x * (3 - 2 * x); var value = smooth * opacity * 255 + 0.5f;
                if (smooth > 0.5f && value < 1f) value = 1f;   // fully see-through is still hoverable: alpha 0 would let the pointer fall through
                uint alpha = (uint)value;
                if (outline < 0 || alpha < 2) { row[i] = alpha << 24; continue; }   // black, premultiplied: only alpha matters
                float gleam = (.32f - Math.Abs(i * perW - .3f)) * 3f * light; gleam = gleam < 0 ? 0 : gleam > .8f ? .8f : gleam;
                float k = Math.Min((.79f - from[i]) * 4.6f, 1f) * alpha * (1f / 255);      // how much of the line this pixel has, premultiplied
                row[i] = alpha << 24 | (uint)((lineR + gleam * (240 - lineR)) * k) << 16 | (uint)((lineG + gleam * (240 - lineG)) * k) << 8 | (uint)((lineB + gleam * (240 - lineB)) * k);
            }
        }
    }

    // The work buffers are pages taken straight from Windows and handed straight back, not arrays: an array this size is only given back by a full collection, which does
    // not run while the settings window is open, so about 9 MB stayed in use after every smooth redraw (measured).
    private static float* _a, _tmp; private static int _room;

    /// Frees the work buffers at once. The smooth 3x redraw needs them nine times as big as a normal frame; keeping that around while
    /// the bar sits idle would hold several megabytes for nothing.
    public static void ReleaseBuffers()
    {
        if (_a != null) Native.VirtualFree((nint)_a, 0, 0x8000 /* MEM_RELEASE */);
        if (_tmp != null) Native.VirtualFree((nint)_tmp, 0, 0x8000);
        _a = _tmp = null; _room = 0;
    }

    /// One pass of a box blur along the rows or the columns; beyond an end the end value repeats. (Walks each line with a pointer
    /// and a step; the sums are added in the same order as ever, so the picture is the same to the last bit.)
    private static void Box(float* src, float* dst, int w, int h, int r, bool horizontal)
    {
        var len = horizontal ? w : h; var lines = horizontal ? h : w; var step = horizontal ? 1 : w; var inv = 1f / (2 * r + 1); var last = len - 1;
        for (var line = 0; line < lines; line++)
        {
            var s = src + (horizontal ? line * w : line); var d = dst + (horizontal ? line * w : line);
            float sum = 0; for (var k = -r; k <= r; k++) sum += s[(k < 0 ? 0 : k > last ? last : k) * step];
            for (var i = 0; i < len; i++)
            {
                d[i * step] = sum * inv;
                var add = i + r + 1; var drop = i - r;
                sum += s[(add > last ? last : add) * step] - s[(drop < 0 ? 0 : drop) * step];
            }
        }
    }

    private static Font Bold(float px, FontStyle style = FontStyle.Bold) => new("Segoe UI", px, style, GraphicsUnit.Pixel);
    private static Font Semi(float px) => new("Segoe UI Semibold", px, FontStyle.Regular, GraphicsUnit.Pixel);

    /// A soft glassy highlight on the black body: a bright thin line that follows the top-left curve and the left wall, a small glint near
    /// the corner, and a faint sheen across the top. It brightens while the liquid moves.
    private static void DrawGloss(Graphics g, Metrics m, Frame fr, GraphicsPath body, float bulge, float motion, float strength, bool lineOnly = false)
    {
        var sc = m.Scale; var round = 1f + 1.4f * (1f - fr.U);
        var rc = Math.Min(m.CornerR * round, Math.Min(fr.W * 0.5f, (fr.Bb - fr.F) * 0.5f));
        var inset = 3.2f * sc; var top = fr.F + inset; var bottom = fr.Bb - rc * 0.55f;
        if (bottom - top < 20 * sc) return;
        var a1 = (int)Math.Clamp((95 + 70 * motion) * strength, 0, 255);
        var save = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; g.SetClip(body);   // the highlight can never leave the black body
        var r = rc * 0.8f;
        using (var path = new GraphicsPath())
        {
            path.AddArc(inset, top, 2 * r, 2 * r, 270, -90);   // along the corner, then down the wall, bowing exactly like the wall does
            var y0 = top + r; var k = (bottom - y0) * 0.33f;
            path.AddBezier(inset, y0, inset - bulge, y0 + k, inset - bulge, bottom - k, inset, bottom);
            using var lg = new LinearGradientBrush(new PointF(0, top), new PointF(0, bottom), Color.FromArgb(a1, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
            using var pen = new Pen(lg, 2.1f * sc) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawPath(pen, path);
        }
        if (lineOnly) { g.Restore(save); return; }   // a strip keeps only the long highlight: the glint and sheen read as stray marks at its end
        using (var glint = new SolidBrush(Color.FromArgb((int)Math.Clamp(150 * strength, 0, 255), 255, 255, 255)))
            g.FillEllipse(glint, inset + r * 1.15f, top - 0.6f * sc, 7.5f * sc, 2.4f * sc);
        var sheenW = Math.Min(fr.W - rc * 2, 120 * sc);
        if (sheenW > 10 * sc)
        {
            using var sheen = new LinearGradientBrush(new PointF(rc, 0), new PointF(rc + sheenW, 0), Color.FromArgb((int)(44 * strength), 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
            using var pen2 = new Pen(sheen, 1.4f * sc) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen2, rc + 3 * sc, fr.F + 1.6f * sc, rc + sheenW, fr.F + 1.6f * sc);
        }
        g.Restore(save);
    }

    private static Color Rgb(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    /// A provider's own colour: its brand colour, the colour-blind safe counterpart, or a grey in mono mode.
    private static Color Brand(string id, Look look) =>
        look.Mono ? (id == "claude" ? Color.FromArgb(0xF2, 0xF2, 0xF2) : Color.FromArgb(0xB4, 0xB4, 0xBC))
                  : Rgb(look.Safe ? ProviderView.SafeOf(ProviderView.DefaultTint(id, 0)) : ProviderView.DefaultTint(id, 0));

    private static Color Al(Color c, int alpha) => alpha >= 255 ? c : Color.FromArgb(c.A * alpha / 255, c);

    /// The gauge of one provider: a ring per limit shown in the small view (the first one inside, the icon and that ring never change size), each in its own colour, the provider's
    /// icon in the middle, and under it the numbers in the same colours. `lines`: 0 to 1, how visible the lines under the gauge are (they
    /// fade out early while the gauge spins away in the closing animation).
    private static void DrawRing(Graphics g, Metrics m, PointF c, ProviderUsage u, Color accent, bool showRemaining, int alpha = 255, float lines = 1f, Look look = default)
    {
        var s = m.Scale; var primary = u.Primary; var stale = u.Status is not ProviderStatus.Ok;
        var shown = u.Shown.Take(ProviderView.MaxSmall).ToList(); var n = Math.Max(1, shown.Count);
        var r = ProviderView.RingR(n) * s; var stroke = ProviderView.RingStroke * s;   // r: the outer edge of the gauge, for the text under it
        Color Tint(UsageWindow w, int i)
        {
            if (look.Mono) return i == 0 ? accent : Color.FromArgb(i == 1 ? 0xB4 : 0x8A, i == 1 ? 0xB4 : 0x8A, i == 1 ? 0xBC : 0x92);
            return u.Tints is { } t && t.TryGetValue(w.Id, out var rgb) ? Rgb(look.Safe ? ProviderView.SafeOf(rgb) : rgb) : accent;
        }
        for (var i = 0; i < n; i++)
        {
            var rr = (ProviderView.RingBase + i * ProviderView.RingPitch) * s;   // the first limit is the inner ring; each further one lies outside it
            var rect = new RectangleF(c.X - rr, c.Y - rr, 2 * rr, 2 * rr);
            using (var track = new Pen(Al(Track, alpha), stroke)) g.DrawEllipse(track, rect);
            if (i >= shown.Count) continue;
            var w = shown[i]; var fraction = (showRemaining ? w.Remaining : w.Used) / 100.0;
            var color = w.Remaining < 15 ? Low : Tint(w, i);
            if (stale) color = Color.FromArgb(175, color);      // old numbers are dimmed a little, not washed out
            if (fraction <= 0.004) continue;
            using var pen = new Pen(Al(color, alpha), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            // Colour-blind safe: a nearly used-up limit is also drawn as a broken ring, so the warning does not depend on seeing red.
            if (look.Safe && w.Remaining < 15) { pen.DashCap = DashCap.Round; pen.DashPattern = [0.9f, 1.5f]; }
            g.DrawArc(pen, rect, -90, (float)Math.Min(359.9, 360 * (look.Safe && w.Remaining < 15 ? Math.Max(fraction, 0.12) : fraction)));
        }
        var glyph = Al(stale ? Color.FromArgb(150, Color.White) : Color.White, alpha); const float gk = 1f;
        if (u.Id == "claude") DrawBurst(g, c, 10.5f * s * gk, glyph); else DrawBlossom(g, c, 11.5f * s * gk, glyph);

        void Note(RectangleF text)
        {
            // for the settings preview: where this gauge and its text ended up, in the surface's own pixels
            if (Probe is not { } list || list.Any(h => h.Id == u.Id)) return;
            var pts = new[] { c, new PointF(c.X + r + stroke / 2, c.Y), text.Location, new PointF(text.Right, text.Bottom) };
            using (var mt = g.Transform) mt.TransformPoints(pts);
            list.Add(new SmallHit(u.Id, pts[0].X, pts[0].Y, Math.Abs(pts[1].X - pts[0].X), text.Width <= 0 ? default : new Area(pts[2].X, pts[2].Y, pts[3].X - pts[2].X, pts[3].Y - pts[2].Y)));
        }
        if (!look.Numbers) { Note(default); return; }      // rings only
        using var brush = new SolidBrush(Al(stale ? Color.FromArgb(185, Color.White) : Color.White, alpha));
        string Mark(UsageWindow w, string text) => look.Safe && w.Remaining < 15 ? text + "!" : text;   // and a "!" on its number
        using var near = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };
        using var far = new StringFormat(near) { Alignment = StringAlignment.Far };
        using var mid = new StringFormat(near) { Alignment = StringAlignment.Center };
        // The text sits on one side of the gauge (`m.Place`): under it, above it, or beside it. `startX`/`endX`: where text beside the
        // gauge starts (to its right) or ends (to its left).
        var place = m.Place; var beside = ProviderView.Sideways(place);
        var gap = r + (ProviderView.RingStroke / 2 + ProviderView.TextGap) * s; var startX = c.X + gap; var endX = c.X - gap;
        var th = ProviderView.TextH(shown.Count) * s;
        if (primary is null)
        {
            // no numbers yet: where they will be, a word says why (amber when something is wrong), or a dash when there is no login at all
            var word = Format.NoData(u); var dash = word == "-";
            using var font = Bold((dash ? 18 : 13) * s);
            using var ink = new SolidBrush(Al(dash || u.Status == ProviderStatus.Loading ? Color.FromArgb(185, Color.White) : Color.FromArgb(0xFF, 0xB0, 0x4D), alpha));
            var at = place switch { TextPlace.Below => new PointF(c.X, c.Y + r + 8 * s), TextPlace.Above => new PointF(c.X, c.Y - r - 30 * s), TextPlace.Right => new PointF(startX, c.Y - 12 * s), _ => new PointF(endX, c.Y - 12 * s) };
            if (!dash) at.Y += 4 * s;
            TextPaint.Draw(g, word, font, ink, at.X, at.Y, place == TextPlace.Right ? near : place == TextPlace.Left ? far : mid);
            Note(default);
            return;
        }
        // Every provider is written the same way, with one limit or several: a line for each limit. The number has the colour of its
        // ring (red when nearly used up); the name is white for the tightest limit and grey for the others. With names switched off
        // only the numbers are shown.
        var textAlpha = (int)(alpha * lines);
        if (textAlpha <= 3 && Probe is null) return;      // no text shows, and nobody asks where it would be
        using var value = Bold(17 * s);
        float nameW = 0, numberW = 0;
        using (var probe = Semi(15f * s))
            foreach (var w in shown)
            {
                nameW = Math.Max(nameW, g.MeasureString(w.Label, probe, PointF.Empty, near).Width);
                numberW = Math.Max(numberW, g.MeasureString(Mark(w, Format.Value(w, showRemaining)), value, PointF.Empty, near).Width);
            }
        // With names the lines are a block only as wide as the longest name and the longest number of this provider. Names end and
        // numbers start at one line down the block, like a table split at a colon, so every name sits right next to its number.
        var half = look.Names ? Math.Min(ProviderView.NamedTextW * s / 2, (nameW + 7 * s + numberW) / 2) : numberW / 2;
        var cxText = place switch { TextPlace.Right => startX + half, TextPlace.Left => endX - half, _ => c.X };      // the middle of the lines
        var y = place switch { TextPlace.Below => c.Y + r + 6 * s, TextPlace.Above => c.Y - r - 5 * s - th, _ => c.Y - shown.Count * 9 * s - 2 * s };
        Note(new RectangleF(cxText - half, y, 2 * half, th));
        alpha = textAlpha; if (alpha <= 3) return;
        brush.Color = Al(stale ? Color.FromArgb(185, Color.White) : Color.White, alpha);
        using var grey = new SolidBrush(Al(Color.FromArgb(stale ? 200 : 255, 0xB4, 0xB4, 0xBC), alpha));
        for (var i = 0; i < shown.Count; i++)
        {
            var w = shown[i];
            var text = Mark(w, Format.Value(w, showRemaining));
            using var number = new SolidBrush(Al(Color.FromArgb(stale ? 210 : 255, w.Remaining < 15 ? Low : Tint(w, i)), alpha));
            if (!look.Names)
            {
                // numbers alone: centred under or over the gauge, or lined up against it when they are beside it
                if (place == TextPlace.Right) TextPaint.Draw(g, text, value, number, startX, y, near);
                else if (place == TextPlace.Left) TextPaint.Draw(g, text, value, number, endX, y, far);
                else TextPaint.Draw(g, text, value, number, c.X, y, mid);
                y += 18 * s; continue;
            }
            var room = 2 * half - numberW - 7 * s;                                     // the names' column
            var size = 15f * s;
            var name = w.Label;
            // A long name beside a short number, while another line has a long number: let this line use the room its own number leaves
            // rather than cutting the name down to two letters.
            var own = g.MeasureString(text, value, PointF.Empty, near).Width;
            using (var probe = Semi(size))
            {
                var lw = g.MeasureString(name, probe, PointF.Empty, near).Width;
                if (lw > room + 0.5f && own < numberW) room += numberW - own;
                if (lw > room + 0.5f && lw > 0) size = Math.Max(11.5f * s, size * room / lw);
            }
            using var label = Semi(size);
            while (name.Length > 2 && g.MeasureString(name, label, PointF.Empty, near).Width > room + 0.5f) name = name[..^1];   // still too long at the smallest readable size: shorten the name
            var split = cxText - half + room;                                          // names end here, numbers start 7 units on
            TextPaint.Draw(g, name, label, ReferenceEquals(w, primary) ? brush : grey, split, y + (17 * s - size) * 0.62f, far);
            TextPaint.Draw(g, text, value, number, split + 7 * s, y, near);
            y += 18 * s;
        }
    }

    /// When set, every gauge drawn adds where it and its text ended up (see SmallHit). Used by the settings preview; null otherwise.
    public static List<SmallHit>? Probe { get; set; }

    // The provider marks are drawn here in the style of each service's logo so they are recognised at a glance.
    // They are not the official artwork; the README says the project is not affiliated with either company.

    private static void DrawBurst(Graphics g, PointF c, float radius, Color color)
    {
        using var pen = new Pen(color, Math.Max(1.8f, radius / 4.2f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        for (var i = 0; i < 12; i++)
        {
            var a = i * Math.PI / 6; var inner = radius * 0.28f; var outer = i % 2 == 0 ? radius : radius * 0.78f;
            g.DrawLine(pen, c.X + (float)Math.Cos(a) * inner, c.Y + (float)Math.Sin(a) * inner, c.X + (float)Math.Cos(a) * outer, c.Y + (float)Math.Sin(a) * outer);
        }
    }

    /// Six interlaced loops, a blossom in the style of OpenAI's mark, for Codex.
    private static void DrawBlossom(Graphics g, PointF c, float r, Color color)
    {
        using var pen = new Pen(color, Math.Max(1.7f, r / 6f)) { LineJoin = LineJoin.Round };
        var state = g.Save();
        g.TranslateTransform(c.X, c.Y);
        for (var i = 0; i < 6; i++)
        {
            g.RotateTransform(60);
            g.DrawEllipse(pen, -r * 0.30f, -r * 0.98f, r * 0.60f, r * 1.10f);
        }
        g.Restore(state);
    }

    /// Shared circular arrow for refresh actions and reset countdowns.
    internal static void DrawRefreshIcon(Graphics g, PointF c, float r, Color color)
    {
        const float start = -40, sweep = 290;
        using var pen = new Pen(color, Math.Max(1.3f, r / 3.4f)) { StartCap = LineCap.Round, EndCap = LineCap.Flat };
        using var fill = new SolidBrush(color);
        g.DrawArc(pen, c.X - r, c.Y - r, 2 * r, 2 * r, start, sweep);
        var a = (start + sweep) * Math.PI / 180; var p = new PointF(c.X + (float)Math.Cos(a) * r, c.Y + (float)Math.Sin(a) * r);
        var tan = new PointF(-(float)Math.Sin(a), (float)Math.Cos(a)); var rad = new PointF((float)Math.Cos(a), (float)Math.Sin(a));
        g.FillPolygon(fill, [new PointF(p.X + tan.X * r * 0.95f, p.Y + tan.Y * r * 0.95f), new PointF(p.X + rad.X * r * 0.75f, p.Y + rad.Y * r * 0.75f), new PointF(p.X - rad.X * r * 0.75f, p.Y - rad.Y * r * 0.75f)]);
    }

    /// The gear: outline style, white on the black disc.
    private static void DrawGear(Graphics g, PointF c, float outer, float scale, int alpha)
    {
        var inner = outer * 0.80f; var pts = new List<PointF>();
        for (var i = 0; i < 6; i++)
            foreach (var (deg, radius) in new[] { (-19.0, inner), (-11.0, outer), (11.0, outer), (19.0, inner) })
            {
                var a = (i * 60 + deg - 90) * Math.PI / 180;
                pts.Add(new PointF(c.X + (float)(Math.Cos(a) * radius), c.Y + (float)(Math.Sin(a) * radius)));
            }
        using var pen = new Pen(Color.FromArgb(alpha, Color.White), 2.2f * scale) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawPolygon(pen, pts.ToArray());
        var hole = outer * 0.36f; g.DrawEllipse(pen, c.X - hole, c.Y - hole, 2 * hole, 2 * hole);
    }

    private static void DrawDetails(Graphics g, Metrics m, RectangleF area, ProviderUsage u, Color accent, bool showRemaining, DateTimeOffset now, int alpha, string? forecast)
    {
        var s = m.Scale;
        using var name = Bold(18 * s); using var label = Semi(15 * s); using var caption = Bold(14 * s); using var note = Semi(14 * s);
        var value = name; var reset = label;      // the same faces at the same sizes
        using var white = new SolidBrush(Color.FromArgb(alpha, Color.White));
        using var grey = new SolidBrush(Color.FromArgb(alpha, 0xCC, 0xCC, 0xD4));
        using var dim = new SolidBrush(Color.FromArgb(alpha, 0xA6, 0xA6, 0xAE));
        using var warn = new SolidBrush(Color.FromArgb(alpha, 0xFF, 0xB0, 0x4D));
        using var accentBrush = new SolidBrush(Color.FromArgb(alpha, accent));
        using var fmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
        using var centre = new StringFormat(fmt) { Alignment = StringAlignment.Center };       // the heading and the notes are centred over the table

        var (headline, hint) = Format.Status(u);
        // a 5-line block shrinks its line height instead of touching the top edge
        var lines = 1 + u.Listed.Count + (forecast is null ? 0 : 1) + (headline.Length > 0 ? 1 : 0) + (hint.Length > 0 ? 1 : 0);
        var lineH = Math.Min(21.5f * s, (area.Height - 8 * s) / lines); var x = area.X; var y = area.Y + (area.Height - lines * lineH) / 2 - 2 * s;
        var colValue = x + 56 * s; var edge = area.Right;

        var mid = (area.X + area.Right) / 2;
        TextPaint.Draw(g, u.Name, name, accentBrush, mid, y, centre); y += lineH;
        // The reset times stand in one column, each starting at the same place after its icon, on every line and for every provider:
        // as wide as the longest time there can be. (Set against the right edge, "4d 4h" began further right than "2h 12m".)
        var resetW = Math.Max(g.MeasureString("23h 59m", reset, PointF.Empty, fmt).Width, g.MeasureString(Format.NotStarted, reset, PointF.Empty, fmt).Width);
        foreach (var win in u.Listed)
        {
            var low = win.Remaining < 15;
            var text = Format.Value(win, showRemaining);
            TextPaint.Draw(g, win.Label, label, grey, x, y + 1.5f * s, fmt);
            TextPaint.Draw(g, text, value, low ? warn : white, colValue, y - 1 * s, fmt);
            var w = g.MeasureString(text, value, PointF.Empty, fmt).Width;
            var resetText = Format.Reset(win, now);
            var rw = resetText.Length > 0 ? Math.Max(resetW, g.MeasureString(resetText, reset, PointF.Empty, fmt).Width) + 20 * s : 0f;
            var word = Format.Caption(showRemaining);     // "left" or "used": dropped when a long value leaves no room before the reset time
            if (colValue + w + 4 * s + g.MeasureString(word, caption, PointF.Empty, fmt).Width <= edge - rw)
                TextPaint.Draw(g, word, caption, dim, colValue + w + 4 * s, y + 2 * s, fmt);
            if (resetText.Length > 0)
            {
                rw -= 20 * s;
                TextPaint.Draw(g, resetText, reset, grey, edge - rw, y + 1.5f * s, fmt);
                DrawRefreshIcon(g, new PointF(edge - rw - 11 * s, y + 11f * s), 5.4f * s, Color.FromArgb(alpha, 0xA6, 0xA6, 0xAE));
            }
            y += lineH;
        }
        if (forecast is not null) { TextPaint.Draw(g, forecast, note, warn, mid, y, centre); y += lineH; }
        if (headline.Length > 0) { TextPaint.Draw(g, headline, note, warn, mid, y, centre); y += lineH; }
        if (hint.Length > 0) TextPaint.Draw(g, hint, note, dim, mid, y, centre);
    }

    /// The tray icon: two concentric rings (the one with less left outside), in the brand colors, filling clockwise from 12 o'clock.
    /// Red when under 15 percent. Drawn on a faint dark disc so it reads on light and dark taskbars alike.
    public static Bitmap TrayRings(IReadOnlyList<ProviderUsage> usage, bool showRemaining, int size, bool mono, bool safe = false)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
        using (var disc = new SolidBrush(Color.FromArgb(0xE6, 0x0A, 0x0A, 0x0C))) g.FillEllipse(disc, 0.5f, 0.5f, size - 1f, size - 1f);
        var rings = usage.Where(u => u.Primary is not null).OrderBy(u => u.Primary!.Remaining).Take(2).ToList();
        var stroke = Math.Max(2f, size / 5.4f);
        for (var i = 0; i < 2; i++)
        {
            var inset = stroke / 2 + 1.2f + i * (stroke + 1.2f); var rect = new RectangleF(inset, inset, size - 2 * inset, size - 2 * inset);
            if (rect.Width < 3) break;
            using var track = new Pen(Color.FromArgb(0x58, 0x58, 0x62), stroke); g.DrawEllipse(track, rect);
            if (i >= rings.Count) continue;
            var u = rings[i]; var p = u.Primary!; var fraction = (showRemaining ? p.Remaining : p.Used) / 100.0;
            if (fraction <= 0.01) continue;
            var color = p.Remaining < 15 ? Low : mono ? Color.White : Brand(u.Id, new Look(1f, false, Safe: safe));
            using var pen = new Pen(color, stroke) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
            g.DrawArc(pen, rect, -90, (float)Math.Min(359.9, 360 * fraction));
        }
        return bmp;
    }
}
