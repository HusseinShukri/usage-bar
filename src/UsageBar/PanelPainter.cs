using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using UsageBar.Core;

namespace UsageBar;

/// Draws the settings panel in the same dark, rounded style as the bar. Works in unscaled units (the caller scales).
internal static class PanelPainter
{
    private static readonly Color Panel = Color.FromArgb(0xFD, 0x0C, 0x0B, 0x0E),
        Track = Color.FromArgb(0x3A, 0x3A, 0x40), Soft = Color.FromArgb(0x18, 0x17, 0x1B), SoftHover = Color.FromArgb(0x34, 0x34, 0x3A),
        Accent = Color.FromArgb(0xFF, 0x87, 0x39), Dim = Color.FromArgb(0x8E, 0x8E, 0x96), Red = Color.FromArgb(0xFF, 0x6B, 0x6B);

    public static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var d = Math.Min(2 * r, Math.Min(w, h)); var p = new GraphicsPath();
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    /// Bold, full-contrast tile labels in both states; the artwork carries the selection cue.
    private static void TileName(Graphics g, string s, RectangleF a)
    {
        using var font = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
        Text(g, s, font, Color.FromArgb(0xE2, 0xE2, 0xEA), a, StringAlignment.Center);
    }

    /// A group of settings, the same on both tabs: a dark rounded frame with an accent dot and the group's name at its top left.
    private static void GroupFrame(Graphics g, Area b, string title, Font font)
    {
        using var frame = Round(b.X - 6, b.Y - 2, b.W + 12, b.H + 4, 11);
        using (var fill = new SolidBrush(Color.FromArgb(20, 17, 20))) g.FillPath(fill, frame);
        using (var rim = new Pen(Color.FromArgb(84, 76, 82), .75f)) g.DrawPath(rim, frame);
        using (var marker = new SolidBrush(Accent)) g.FillEllipse(marker, b.X + 3, b.Y + 8, 4, 4);
        Text(g, title, font, Color.White, new(b.X + 13, b.Y, b.W - 13, 20), StringAlignment.Near);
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

    /// A choice or switch in the look of the Position artwork (Assets/PositionTiles.png): a dark rounded tile in a plain rim;
    /// the chosen one (or a switch that is on) has the orange-to-pink line with its glow instead.
    private static void TileFrame(Graphics g, float cx, float top, float w, float h, bool chosen, bool hover = false)
    {
        var x = cx - w / 2;
        using var tile = Round(x + 0.5f, top + 0.5f, w - 1, h - 1, Math.Min(9.6f, h * 0.36f));
        using (var face = new LinearGradientBrush(new RectangleF(x, top - 1, w, h + 2), Color.FromArgb(26, 20, 26), Color.FromArgb(10, 10, 15), 90f)) g.FillPath(face, tile);
        if (!chosen) { using var rim = new Pen(hover ? Color.FromArgb(168, 162, 170) : Color.FromArgb(96, 92, 98), .8f); g.DrawPath(rim, tile); return; }
        foreach (var (width, alpha) in new[] { (6f, 14), (3.8f, 30), (2.3f, 54) }) { using var glow = new Pen(Color.FromArgb(alpha, 255, 104, 62), width); g.DrawPath(glow, tile); }
        using var ink = new LinearGradientBrush(new PointF(x, top), new PointF(x + w, top + h), Color.FromArgb(255, 156, 76), Color.FromArgb(246, 70, 112));
        using var line = new Pen(ink, 1.15f); g.DrawPath(line, tile);
    }

    /// The picture on such a tile, in the artwork's own terms: a small screen in a light rim, white strokes, and the bar as an orange
    /// pill at the screen's right edge. `id`: the control; `i`: which of its choices.
    private static void TileGlyph(Graphics g, string id, int i, float cx, float cy, float h)
    {
        using var ink = new Pen(Color.White, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var frame = new Pen(Color.FromArgb(0xD8, 0xC8, 0xC8, 0xCE), 1.3f); using var pane = new SolidBrush(Color.FromArgb(0x2A, 0x2B, 0x31));
        using var mark = new SolidBrush(Accent); using var white = new SolidBrush(Color.FromArgb(0xF2, 0xF2, 0xF4));
        void Screen(float sx, float sy, float sw, float sh, Pen? edge = null) { using var p = Round(sx, sy, sw, sh, 4.5f); g.FillPath(pane, p); g.DrawPath(edge ?? frame, p); }
        void Pill(float w = 5, float tall = 13) { using var p = Round(cx + 20 - 3.5f - w, cy - tall / 2, w, tall, Math.Min(2.5f, w / 2)); g.FillPath(mark, p); }
        switch (id)
        {
            case "idle":
            {
                // how the bar rests on its edge: open with its details, as gauges, as a sliver, or as a sliver that opens on a click
                Screen(cx - 20, cy - 12, 40, 24);
                using var dark = new Pen(Color.FromArgb(0x4A, 0x1E, 0x08), 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round }; using var dot = new SolidBrush(Color.FromArgb(0x4A, 0x1E, 0x08));
                if (i == 0) { Pill(17, 16); float bx = cx + 20 - 3.5f - 17; g.DrawLine(dark, bx + 4, cy - 3, bx + 13, cy - 3); g.DrawLine(dark, bx + 4, cy + 3, bx + 10, cy + 3); }
                else if (i == 1) { Pill(7.5f, 16); float bx = cx + 20 - 3.5f - 3.75f; g.FillEllipse(dot, bx - 1.7f, cy - 5.2f, 3.4f, 3.4f); g.FillEllipse(dot, bx - 1.7f, cy + 1.8f, 3.4f, 3.4f); }
                else Pill(3.6f, 13);
                if (i == 3) { using var ring = new Pen(Color.White, 1.4f); g.FillEllipse(white, cx - 6.2f, cy - 2.2f, 4.4f, 4.4f); g.DrawEllipse(ring, cx - 9.5f, cy - 5.5f, 11, 11); }
                break;
            }
            case "interval":
            {
                // a clock face with the minutes shaded
                var minutes = BarSettings.Intervals[Math.Min(i, BarSettings.Intervals.Length - 1)]; var r = h / 2 - 4f; var sweep = Math.Max(6f, minutes * 6f);
                g.FillEllipse(pane, cx - r, cy - r, 2 * r, 2 * r); g.FillPie(mark, cx - r, cy - r, 2 * r, 2 * r, -90, sweep); g.DrawEllipse(frame, cx - r, cy - r, 2 * r, 2 * r);
                using var hand = new Pen(Color.White, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round }; var ang = (sweep - 90) * MathF.PI / 180f;
                g.DrawLine(hand, cx, cy, cx, cy - r + 2); g.DrawLine(hand, cx, cy, cx + (r - 2) * MathF.Cos(ang), cy + (r - 2) * MathF.Sin(ang));
                break;
            }
            case "speed":
            {
                // how the bar comes out of the edge: slowly, as a wave; fast, with speed lines; or at once, as a flash
                if (i == 0) { var pts = new PointF[25]; for (var k = 0; k < pts.Length; k++) { var u = k / 24f; pts[k] = new PointF(cx - 13 + 26 * u, cy + 4.2f * MathF.Sin(u * MathF.PI * 4)); } g.DrawLines(ink, pts); }
                else if (i == 1) { foreach (var (dy, from) in new[] { (-5f, -4f), (0f, -13f), (5f, -8f) }) g.DrawLine(ink, cx + from, cy + dy, cx + 13, cy + dy); }
                else g.FillPolygon(white, [new PointF(cx + 2.4f, cy - 8.5f), new PointF(cx - 5.5f, cy + 1.3f), new PointF(cx - 0.5f, cy + 1.3f), new PointF(cx - 2.4f, cy + 8.5f), new PointF(cx + 5.5f, cy - 1.3f), new PointF(cx + 0.5f, cy - 1.3f)]);
                break;
            }
            case "ontop":        // two windows, and the bar over both
            {
                using var back = new Pen(Color.FromArgb(0x78, 0xC8, 0xC8, 0xCE), 1.3f);
                Screen(cx - 20, cy - 13, 28, 17, back); Screen(cx - 11, cy - 6, 31, 19);
                using var p = Round(cx + 11.5f, cy - 11, 5, 16, 2.5f); using var gap = new Pen(Color.FromArgb(0x14, 0x12, 0x16), 1.6f); g.DrawPath(gap, p); g.FillPath(mark, p);
                break;
            }
            case "forecast":     // a warning sign beside the bar
                Screen(cx - 20, cy - 12, 40, 24); Pill();
                g.DrawPolygon(ink, [new PointF(cx - 5, cy - 7), new PointF(cx - 13, cy + 6), new PointF(cx + 3, cy + 6)]);
                g.DrawLine(ink, cx - 5, cy - 2.4f, cx - 5, cy + 1); g.FillEllipse(white, cx - 6, cy + 2.6f, 2, 2);
                break;
            case "fullscreen":   // a video over the whole screen, and the bar only a hollow outline: it is hidden while this plays
            {
                Screen(cx - 20, cy - 12, 40, 24);
                g.FillPolygon(white, [new PointF(cx - 9, cy - 6), new PointF(cx + 1.5f, cy), new PointF(cx - 9, cy + 6)]);
                using var gone = new Pen(Accent, 1.2f); using var p = Round(cx + 20 - 8.5f, cy - 6.5f, 5, 13, 2.5f); g.DrawPath(gone, p);
                break;
            }
            default:             // "autostart": the power sign, and the bar already there
                Screen(cx - 20, cy - 12, 40, 24); Pill();
                g.DrawArc(ink, cx - 10.5f, cy - 5, 11, 11, -60, 300); g.DrawLine(ink, cx - 5, cy - 6.5f, cx - 5, cy - 0.5f);
                break;
        }
    }

    // The pictures the window uses: loaded when it first paints them, freed when it closes.
    private static Bitmap? _wave, _places;
    internal static void Release() { _wave?.Dispose(); _wave = null; _places?.Dispose(); _places = null; }
    private static Bitmap Picture(ref Bitmap? kept, string file)
    {
        if (kept is not null) return kept;
        using var stream = typeof(PanelPainter).Assembly.GetManifestResourceStream("UsageBar.Assets." + file)!;
        using var source = new Bitmap(stream);
        return kept = new Bitmap(source);
    }

    /// One Position choice, from the artwork in Assets/PositionTiles.png (four cells side by side, each a tile with its glowing
    /// orange-to-pink line and room for the glow). The chosen tile is drawn whole; the others without the line, in a plain rim.
    private static void PlaceTile(Graphics g, int choice, bool chosen, float cx, float top, float side)
    {
        const float cellW = 200, cellH = 203, pitch = 202, room = 13.2f, tileW = cellW - 2 * room, corner = 34.8f;   // measured on the picture, in its pixels
        var k = side / tileW; var art = Picture(ref _places, "PositionTiles.png");
        var dest = new RectangleF(cx - cellW * k / 2, top - room * k, cellW * k, cellH * k);
        var state = g.Save(); g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        const float inset = 6;      // inside the line and its glow
        using var face = Round(dest.X + (room + inset) * k, dest.Y + (room + inset) * k, (tileW - 2 * inset) * k, (cellH - 2 * room - 2 * inset) * k, (corner - inset) * k);
        if (!chosen) g.SetClip(face, CombineMode.Intersect);
        g.DrawImage(art, dest, new RectangleF(choice * pitch, 0, cellW, cellH), GraphicsUnit.Pixel);
        g.Restore(state);
        if (!chosen) { using var rim = new Pen(Color.FromArgb(96, 92, 98), .8f); g.DrawPath(rim, face); }
    }

    internal static void Text(Graphics g, string text, Font font, Color color, RectangleF area, StringAlignment align)
    {
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = align, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        TextPaint.Draw(g, text, font, brush, area, fmt);
    }

    [ThreadStatic] private static bool _inSupersample;

    // A setting that is on, or a chosen picture: a dark tint of the accent colour, and the brighter accent drawn on it.
    private static readonly Color Tint = Color.FromArgb(0x30, 0x1A, 0x15), TintInk = Color.FromArgb(0xFF, 0x8A, 0x5C);

    // Set while only a part is being painted: where that part starts on the 3x picture, and its box in panel units (controls outside it are skipped).
    private static PointF? _partOrigin; private static Area _partBox;

    /// Paints only the part of the panel inside `part` (panel units) onto a picture that already holds the rest, exactly as a full
    /// Draw would. A highlight moving from one row to the next costs a few ms this way instead of the whole window.
    public static void DrawPart(Graphics g, float scale, IReadOnlyList<Control> controls, float height, SettingsModel model, string? hover, string? pressed, int pxW, int pxH,
        float width, PreviewState? preview, Area part)
    {
        const float reach = 8;            // a highlight may reach this far past its control (a row's is 6 wider on each side)
        int l = Math.Max(0, (int)Math.Floor((part.X - reach) * scale)), t = Math.Max(0, (int)Math.Floor((part.Y - reach) * scale));
        int r = Math.Min(pxW, (int)Math.Ceiling((part.Right + reach) * scale)), b = Math.Min(pxH, (int)Math.Ceiling((part.Bottom + reach) * scale));
        if (r > l && b > t) DrawBox(g, scale, controls, height, model, hover, pressed, pxW, pxH, width, preview, l, t, r, b);
    }

    /// Paints the pixels l..r, t..b of the panel: drawn three times larger off to the side and shrunk onto `g` (smooth edges and text).
    private static void DrawBox(Graphics g, float scale, IReadOnlyList<Control> controls, float height, SettingsModel model, string? hover, string? pressed, int pxW, int pxH,
        float width, PreviewState? preview, int l, int t, int r, int b)
    {
        const int k = 3, margin = 6;      // the margin is drawn too but not copied: the smooth shrink looks at a few neighbouring pixels
        int ol = Math.Max(0, l - margin), ot = Math.Max(0, t - margin), or = Math.Min(pxW, r + margin), ob = Math.Min(pxH, b + margin);
        int bw = (or - ol) * k, bh = (ob - ot) * k;
        // Pages straight from Windows (they arrive zeroed) and straight back: memory from the ordinary heap stayed in use after
        // being freed, about 12 MB after a run of highlight moves (measured).
        var memory = Native.VirtualAlloc(0, (nuint)(bw * bh * 4), 0x3000 /* MEM_COMMIT | MEM_RESERVE */, 4 /* PAGE_READWRITE */);
        if (memory == 0) throw new OutOfMemoryException();
        try
        {
            using var big = new Bitmap(bw, bh, bw * 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, memory);
            using (var bg = Graphics.FromImage(big))
            {
                _inSupersample = true; _partOrigin = new PointF(ol * k, ot * k); _partBox = new Area(ol / scale - 2, ot / scale - 2, (or - ol) / scale + 4, (ob - ot) / scale + 4);
                try { Draw(bg, scale * k, controls, height, model, hover, pressed, bw, bh, crisp: false, width, preview); } finally { _inSupersample = false; _partOrigin = null; }
            }
            var state = g.Save();
            g.SetClip(new Rectangle(l, t, r - l, b - t));
            g.CompositingMode = CompositingMode.SourceCopy; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(big, new Rectangle(ol, ot, or - ol, ob - ot), 0, 0, bw, bh, GraphicsUnit.Pixel);
            g.Restore(state);
        }
        finally { Native.VirtualFree(memory, 0, 0x8000 /* MEM_RELEASE */); }
    }

    /// Height of one band of a full repaint, in pixels. The whole window at three times its size is 15 MB for a moment; in bands
    /// the largest piece is about 6 MB, so opening the window or changing tab does not spike the memory in use.
    /// USAGEBAR_NOBANDS=1 paints in one piece (to compare the two).
    internal static int Band = Environment.GetEnvironmentVariable("USAGEBAR_NOBANDS") == "1" ? int.MaxValue : 320;

    // Picture choices and segmented rows have selection feedback, but no hover feedback.
    internal static bool PaintsHover(ControlKind kind) => kind is ControlKind.Slider or ControlKind.Add or ControlKind.IconToggle
        or ControlKind.Chip or ControlKind.Swatch or ControlKind.Pick or ControlKind.Button;

    public static void Draw(Graphics g, float scale, IReadOnlyList<Control> controls, float height, SettingsModel model, string? hover, string? pressed, int pxW, int pxH, bool crisp = false,
        float width = PanelLayout.Width, PreviewState? preview = null)
    {
        if (crisp && !_inSupersample)
        {
            // The first band ends just under the preview, so the preview (the costly part) is painted once, not once per band it crosses.
            var first = controls.FirstOrDefault(c => c.Kind == ControlKind.Preview) is { } pv ? (int)Math.Ceiling((pv.Bounds.Bottom + 10) * scale) : Band;
            for (int top = 0, bottom; top < pxH; top = bottom)
            {
                bottom = (int)Math.Min(pxH, Band == int.MaxValue ? pxH : top == 0 ? first : (long)top + Band);
                if (pxH - bottom < 24) bottom = pxH;                 // no sliver of a last band
                DrawBox(g, scale, controls, height, model, hover, pressed, pxW, pxH, width, preview, 0, top, pxW, bottom);
            }
            return;
        }
        TextPaint.HaloAlpha = 0;
        g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.Clear(Color.Transparent);
        if (_partOrigin is { } origin) g.TranslateTransform(-origin.X, -origin.Y);
        g.ScaleTransform(scale, scale);
        using (var shape = Round(0.5f, 0.5f, width - 1, height - 1, 22)) { using var fill = new SolidBrush(Panel); g.FillPath(fill, shape); using var edgeInk = new LinearGradientBrush(new PointF(0,0), new PointF(width,height), Color.FromArgb(255,133,70), Color.FromArgb(238,60,104)); using var edge = new Pen(edgeInk, 1.35f); g.DrawPath(edge, shape); }
        using var title = new Font("Segoe UI", 17, FontStyle.Bold, GraphicsUnit.Pixel); using var label = new Font("Segoe UI Semibold", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var value = new Font("Segoe UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel); using var small = new Font("Segoe UI Semibold", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var seg = new Font("Segoe UI Semibold", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel); using var segOn = new Font("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);

        foreach (var c in controls)
        {
            var b = IsGroup(c) ? GroupArea(controls, c) : c.Bounds; var isHover = c.Id == hover;
            if (_partOrigin is not null && (b.Right < _partBox.X || b.X > _partBox.Right || b.Bottom < _partBox.Y || b.Y > _partBox.Bottom)) continue;
            switch (c.Kind)
            {
                case ControlKind.Title: Text(g, c.Label, title, Color.White, new(b.X, b.Y, b.W, b.H), StringAlignment.Center); break;
                case ControlKind.Caption:
                    if (IsGroup(c)) GroupFrame(g, b, c.Label, label);
                    else Text(g, c.Label, small, Dim, new(b.X, b.Y, b.W, b.H), StringAlignment.Center);
                    break;
                case ControlKind.Slider:
                {
                    // in a group frame like every other setting: its name at the top left, the value at the top right, the line under them
                    GroupFrame(g, b, c.Label, label);
                    Text(g, model.Display(c), value, Accent, new(b.X, b.Y, b.W - 4, 20), StringAlignment.Far);
                    var t = c.Track; var cy = t.Y + t.H / 2; var fraction = (float)((model.Number(c.Id) - c.Min) / (c.Max - c.Min)); var tx = t.X + fraction * t.W;
                    using (var back = Round(t.X - 9, cy - 3, t.W + 18, 6, 3)) { using var br = new SolidBrush(Track); g.FillPath(br, back); }
                    using (var front = Round(t.X - 9, cy - 3, tx - t.X + 9, 6, 3)) { using var br = new SolidBrush(Accent); g.FillPath(br, front); }
                    var r = c.Id == pressed ? 10f : isHover ? 9.5f : 8.5f;
                    g.FillEllipse(Brushes.White, tx - r, cy - r, 2 * r, 2 * r);
                    break;
                }
                case ControlKind.Segmented:
                {
                    Text(g, c.Label, label, Color.White, new(b.X, b.Y, b.W, 20), StringAlignment.Center);
                    var t = c.Track; using (var strip = Round(t.X, t.Y, t.W, t.H, t.H / 2)) { using var br = new SolidBrush(Soft); g.FillPath(br, strip); }
                    var n = c.Options!.Length; var sw = t.W / n; var chosen = model.Index(c.Id);
                    for (var i = 0; i < n; i++)
                    {
                        var cell = new RectangleF(t.X + i * sw, t.Y, sw, t.H);
                        if (i == chosen) { using var pill = Round(cell.X + 3, cell.Y + 3, cell.Width - 6, cell.Height - 6, (cell.Height - 6) / 2); using var face = new SolidBrush(Tint); g.FillPath(face, pill); using var halo = new Pen(Color.FromArgb(62, 255, 103, 35), 3.6f); g.DrawPath(halo, pill); using var rim = new Pen(Color.FromArgb(255, 156, 74), 1.15f); g.DrawPath(rim, pill); }
                        Text(g, c.Options[i], i == chosen ? segOn : seg, i == chosen ? Color.White : Color.FromArgb(0xC4, 0xC4, 0xCC), cell, StringAlignment.Center);
                    }
                    break;
                }
                case ControlKind.Tiles:
                {
                    // One tile per choice with its picture, the chosen one with the glowing line, its name underneath.
                    GroupFrame(g, b, c.Label, label);
                    bool behavior = c.Id is "idle" or "speed" or "position" or "interval";
                    var t = c.Track; var n = c.Options!.Length; var gap = c.Id is "under" or "show" ? 6f : 8f; var tw = (t.W - (n - 1) * gap) / n; var chosen = model.Index(c.Id); var ph = t.H - 20;
                    for (var i = 0; i < n; i++)
                    {
                        var x = t.X + i * (tw + gap); var on = i == chosen;
                        if (c.Id is "under" or "show")
                        {
                            // What is written by the gauges / what the rings count: a small gauge with its text.
                            using var tiny = new Font("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
                            var grey = Color.FromArgb(0xC4, 0xC4, 0xCC);
                            TileFrame(g, x + tw / 2, t.Y, tw, ph, on);
                            var used = c.Id == "show" && i == 1; var words = c.Id == "show" || i < 2; float pcy = t.Y + ph / 2, rx = words ? x + tw / 2 - 12.5f : x + tw / 2;     // the gauge and its text are centred in the cell as a pair
                            using (var track = new Pen(Track, 3.4f)) g.DrawEllipse(track, rx - 7.5f, pcy - 7.5f, 15, 15);
                            using (var arc = new Pen(on ? TintInk : grey, 3.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(arc, rx - 7.5f, pcy - 7.5f, 15, 15, -90, used ? 97 : 263);
                            if (words)
                            {
                                var tx = rx + 12; var numC = on ? Color.White : grey;
                                if (c.Id == "under" && i == 0) { Text(g, "5h", tiny, grey, new(tx, pcy - 12, 30, 12), StringAlignment.Near); Text(g, "73%", tiny, numC, new(tx, pcy - 1, 30, 12), StringAlignment.Near); }
                                else Text(g, used ? "27%" : "73%", tiny, numC, new(tx, pcy - 6, 30, 12), StringAlignment.Near);
                            }
                            TileName(g, c.Options[i], new(x - 4, t.Y + ph + 1, tw + 8, 19));
                            continue;
                        }
                        if (behavior)
                        {
                            // one tile per choice, as wide as a Position tile, its picture in the middle and its name under it
                            if (c.Id == "position") PlaceTile(g, i, on, x + tw / 2, t.Y, ph);
                            else { TileFrame(g, x + tw / 2, t.Y, Math.Min(tw, 48), ph, on); TileGlyph(g, c.Id, i, x + tw / 2, t.Y + ph / 2, ph); }
                            TileName(g, c.Options[i], new(x - 4, t.Y + ph + 1, tw + 8, 19));
                            continue;
                        }
                        using var tile = Round(x + 0.5f, t.Y + 0.5f, tw - 1, ph - 1, 10);
                        TileFrame(g, x + tw / 2, t.Y, tw, ph, on);
                        var st = g.Save(); g.SetClip(tile, CombineMode.Intersect);
                        float cy = t.Y + ph / 2;
                        switch (c.Id)
                        {
                            case "colors":
                            {
                                // the set's own colours as a row of dots
                                int[] set = i == 0 ? ProviderView.Palette : i == 1 ? ProviderView.SafePalette : [0xE86A3F, 0xB4B4BC, 0x8A8A92, 0xF2F2F2, 0xB4B4BC];
                                const int dots = 5; var step = Math.Min(17f, (tw - 16) / dots); var x0 = x + (tw - step * (dots - 1)) / 2;
                                for (var k = 0; k < dots; k++) { using var dot = new SolidBrush(Color.FromArgb(255, (set[k] >> 16) & 255, (set[k] >> 8) & 255, set[k] & 255)); g.FillEllipse(dot, x0 + k * step - 5.5f, cy - 5.5f, 11, 11); }
                                break;
                            }
                        }
                        g.Restore(st);
                        TileName(g, c.Options[i], new(x - 4, t.Y + ph + 1, tw + 8, 19));
                    }
                    break;
                }
                case ControlKind.Add:
                {
                    // A provider that is off, waiting in the preview's corner: a dashed pill "+ Name". A click puts it back on the bar.
                    using var pill = Round(b.X + 0.5f, b.Y + 0.5f, b.W - 1, b.H - 1, (b.H - 1) / 2);
                    using (var br = new SolidBrush(isHover ? Color.FromArgb(0x70, Accent) : Color.FromArgb(0xB0, 0x10, 0x12, 0x18))) g.FillPath(br, pill);
                    using (var line = new Pen(isHover ? Accent : Color.FromArgb(0xB0, 255, 255, 255), 1.3f) { DashStyle = isHover ? DashStyle.Solid : DashStyle.Dash }) g.DrawPath(line, pill);
                    using (var plus = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) { g.DrawLine(plus, b.X + 9, b.Y + b.H / 2, b.X + 19, b.Y + b.H / 2); g.DrawLine(plus, b.X + 14, b.Y + b.H / 2 - 5, b.X + 14, b.Y + b.H / 2 + 5); }
                    Text(g, c.Label, segOn, Color.White, new(b.X + 24, b.Y, b.W - 28, b.H), StringAlignment.Near);
                    break;
                }
                case ControlKind.IconToggle:
                {
                    // A yes/no setting as a tile with its name under it, like the tiles of a choice. On: the glowing line.
                    var ph = b.H - 20; var cx = b.X + b.W / 2;
                    TileFrame(g, cx, b.Y, Math.Min(b.W, 48), ph, model.Flag(c.Id), isHover);
                    TileGlyph(g, c.Id, 0, cx, b.Y + ph / 2, ph);
                    TileName(g, c.Label, new(b.X - 4, b.Y + ph + 1, b.W + 8, 19));
                    break;
                }
                case ControlKind.Chip:
                {
                    // A ring (or the bar outline) to show: its colour dot, its name, and the glowing line when it is on.
                    var on = model.Flag(c.Id);
                    TileFrame(g, b.X + b.W / 2, b.Y, b.W, b.H, on, isHover);      // the tile of the Behavior tab: a shown ring has the glowing line
                    Text(g, c.Label, segOn, Color.White, new(b.X + 16, b.Y, b.W - 20, b.H), StringAlignment.Center);
                    break;
                }
                case ControlKind.Swatch:
                {
                    // The limit's colour, on the chip. Bigger under the pointer, to show it can be clicked.
                    var rgb = model.Tint(c.Id); var r = isHover ? 6.5f : 5f; var cx = b.X + 13; var cy = b.Y + b.H / 2;
                    using var dot = new SolidBrush(Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255)); g.FillEllipse(dot, cx - r, cy - r, 2 * r, 2 * r);
                    break;
                }
                case ControlKind.Pick:
                {
                    // One of the colours to choose from. The current one has a white ring; the one under the pointer grows.
                    var rgb = model.PickTint(c.Id); var r = isHover ? 10f : 8.5f; var cx = b.X + b.W / 2; var cy = b.Y + b.H / 2;
                    using var dot = new SolidBrush(Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255)); g.FillEllipse(dot, cx - r, cy - r, 2 * r, 2 * r);
                    if (model.IsPicked(c.Id)) { using var ring = new Pen(Color.White, 1.8f); g.DrawEllipse(ring, cx - r - 3.2f, cy - r - 3.2f, 2 * r + 6.4f, 2 * r + 6.4f); }
                    break;
                }
                case ControlKind.Button:
                {
                    if (c.Id is "refresh" or "reset")
                    {
                        // One-shot actions: a wide tile each, the picture over its name; the whole tile is clickable and lights up under the pointer.
                        TileFrame(g, b.X + b.W / 2, b.Y, b.W, b.H, isHover);
                        float cx = b.X + b.W / 2, cy = b.Y + 15.5f;
                        if (c.Id == "refresh") Painter.DrawRefreshIcon(g, new(cx, cy), 7f, Color.White);
                        else
                        {
                            // the bar going back to the middle of the right edge
                            using var ink = new Pen(Color.White, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                            using var rim = new Pen(Color.FromArgb(0xD8, 0xC8, 0xC8, 0xCE), 1.3f); using var pane = new SolidBrush(Color.FromArgb(0x2A, 0x2B, 0x31)); using var mark = new SolidBrush(Accent);
                            using (var screen = Round(cx - 14, cy - 8.5f, 28, 17, 3.5f)) { g.FillPath(pane, screen); g.DrawPath(rim, screen); }
                            using (var pill = Round(cx + 7.5f, cy - 4.5f, 3.8f, 9, 1.9f)) g.FillPath(mark, pill);
                            g.DrawLine(ink, cx - 8.5f, cy, cx + 2.5f, cy); g.DrawLines(ink, [new PointF(cx - 0.5f, cy - 3), new PointF(cx + 2.5f, cy), new PointF(cx - 0.5f, cy + 3)]);
                        }
                        Text(g, c.Label, segOn, Color.White, new(b.X, b.Y + 28, b.W, 16), StringAlignment.Center);
                        break;
                    }
                    var offer = c.Id == "update";        // a newer version is out: the one pill in the accent colour
                    using (var pill = Round(b.X, b.Y, b.W, b.H, b.H / 2)) { using var br = new SolidBrush(offer ? (isHover ? Color.FromArgb(0xF4, 0x7C, 0x52) : Accent) : isHover ? SoftHover : Soft); g.FillPath(br, pill); }
                    Text(g, c.Label, seg, c.Id == "exit" ? Red : Color.White, new(b.X, b.Y, b.W, b.H), StringAlignment.Center);
                    break;
                }
                case ControlKind.Preview:
                {
                    // A small piece of desktop with the real bar drawn on it, at the edge it is docked to. On top of it: a capsule round
                    // each gauge's text (it can be dragged round the gauge) and a halo on the gauge under the pointer (it can be dragged
                    // to another place in the order).
                    using var box = Round(b.X, b.Y, b.W, b.H, 16);
                    using (var bg = new LinearGradientBrush(new PointF(b.X, b.Y), new PointF(b.Right, b.Bottom), Color.FromArgb(0x30, 0x3A, 0x52), Color.FromArgb(0x17, 0x1A, 0x24))) g.FillPath(bg, box);
                    var st = g.Save(); g.SetClip(box, CombineMode.Intersect);
                    // A taller box shows the middle of the picture, enlarged: stretching the whole of it over the box would pull the waves tall.
                    var wave = Picture(ref _wave, "PreviewWave.jpg"); var tall = b.H / PanelLayout.PreviewH;
                    if (tall <= 1f) g.DrawImage(wave, new RectangleF(b.X, b.Y, b.W, b.H));
                    else g.DrawImage(wave, new RectangleF(b.X, b.Y, b.W, b.H), new RectangleF(wave.Width * (1 - 1 / tall) / 2, 0, wave.Width / tall, wave.Height), GraphicsUnit.Pixel);
                    if (preview is not null)
                    {
                        if (preview.Paint is not null) { preview.Hits = preview.Paint(g, b, scale, out var body); preview.Bar = body; }
                        TextPaint.HaloAlpha = 0;      // the bar's painter sets its own halo: put the panel's back
                        foreach (var h in preview.Hits)
                        {
                            var grabbed = preview.Grab is { } gr && gr.Id == h.Id; var hot = preview.Hot is { } ht && ht.Id == h.Id;
                            var textOn = (grabbed && preview.Grab!.Value.Kind == "text") || (preview.Grab is null && hot && preview.Hot!.Value.Kind == "text");
                            var ringOn = (grabbed && preview.Grab!.Value.Kind == "ring") || (preview.Grab is null && hot && preview.Hot!.Value.Kind == "ring");
                            if (h.Text.W > 0)
                            {
                                using var cap = Round(h.Text.X - 7, h.Text.Y - 3, h.Text.W + 14, h.Text.H + 6, Math.Min(13, (h.Text.H + 6) / 2));
                                if (textOn) { using var fill = new SolidBrush(Color.FromArgb(46, Accent)); g.FillPath(fill, cap); }
                                using var line = new Pen(Color.FromArgb(textOn ? 255 : 150, Accent), textOn ? 1.6f : 1.1f) { DashStyle = textOn ? DashStyle.Solid : DashStyle.Dash };
                                g.DrawPath(line, cap);
                            }
                            if (preview.Hits.Count > 1 && preview.Place is { } where && preview.Grab is null)
                            {
                                // the x that takes this provider off the bar: red under the pointer
                                var (bx, by) = ProviderView.BadgeAt(h, where()); const float br = ProviderView.BadgeR; var hotX = hot && preview.Hot!.Value.Kind == "remove";
                                using (var disc = new SolidBrush(hotX ? Red : Color.FromArgb(0xF0, 0x2A, 0x2C, 0x34))) g.FillEllipse(disc, bx - br, by - br, 2 * br, 2 * br);
                                using (var rim = new Pen(Color.FromArgb(hotX ? 255 : 0x90, 255, 255, 255), 1f)) g.DrawEllipse(rim, bx - br, by - br, 2 * br, 2 * br);
                                using var cross = new Pen(Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                                g.DrawLine(cross, bx - 2.6f, by - 2.6f, bx + 2.6f, by + 2.6f); g.DrawLine(cross, bx - 2.6f, by + 2.6f, bx + 2.6f, by - 2.6f);
                            }
                            if (ringOn) { using var halo = new Pen(Color.FromArgb(230, 255, 255, 255), 1.6f) { DashStyle = DashStyle.Dash }; g.DrawEllipse(halo, h.Cx - h.R - 5, h.Cy - h.R - 5, 2 * h.R + 10, 2 * h.R + 10); }
                        }
                        if (preview.Bar.W > 0 && preview.Side is { } docked && preview.Grab is not { Kind: "text" or "ring" })
                        {
                            // the size handle: a dot on the middle of the bar's inner edge, with a groove along the way it moves
                            var side = docked(); var (hx, hy) = ProviderView.HandleAt(preview.Bar, side); const float hr = ProviderView.HandleR;
                            var on = preview.Grab is { Kind: "size" } || (preview.Grab is null && preview.Hot is { Kind: "size" });
                            using (var disc = new SolidBrush(on ? Accent : Color.FromArgb(0xF0, 0x2A, 0x2C, 0x34))) g.FillEllipse(disc, hx - hr, hy - hr, 2 * hr, 2 * hr);
                            using (var rim = new Pen(Color.FromArgb(on ? 255 : 0x90, 255, 255, 255), 1f)) g.DrawEllipse(rim, hx - hr, hy - hr, 2 * hr, 2 * hr);
                            using var groove = new Pen(Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                            if (side.IsVertical()) g.DrawLine(groove, hx - 3, hy, hx + 3, hy); else g.DrawLine(groove, hx, hy - 3, hx, hy + 3);
                        }
                    }
                    g.Restore(st);
                    using (var edge = new Pen(Color.FromArgb(246,72,109), 1.35f)) g.DrawPath(edge, box);
                    break;
                }
            }
        }
    }
}
