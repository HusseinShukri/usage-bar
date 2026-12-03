using SkiaSharp;
using UsageBar.Core;

namespace UsageBar.Desktop.Painting;

/// The parts of the bar: gloss, gauges, provider marks, gear, refresh arrow and the details text (see Painter.cs).
public static partial class SkiaPainter
{
    internal static SKPaint Fill(SKColor c) => new() { Color = c, IsAntialias = true, Style = SKPaintStyle.Fill };

    /// A GDI+ Pen: width, caps (Flat = Butt) and join (Miter by default, limit 10 as in GDI+).
    internal static SKPaint Stroke(SKColor c, float width, SKStrokeCap cap = SKStrokeCap.Butt, SKStrokeJoin join = SKStrokeJoin.Miter) =>
        new() { Color = c, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width, StrokeCap = cap, StrokeJoin = join, StrokeMiter = 10 };

    /// A soft glassy highlight on the black body (see Painter.DrawGloss).
    private static void DrawGloss(SKCanvas g, Metrics m, Frame fr, SKPath body, float bulge, float motion, float strength, bool lineOnly = false)
    {
        var sc = m.Scale; var round = 1f + 1.4f * (1f - fr.U);
        var rc = Math.Min(m.CornerR * round, Math.Min(fr.W * 0.5f, (fr.Bb - fr.F) * 0.5f));
        var inset = 3.2f * sc; var top = fr.F + inset; var bottom = fr.Bb - rc * 0.55f;
        if (bottom - top < 20 * sc) return;
        var a1 = (int)Math.Clamp((95 + 70 * motion) * strength, 0, 255);
        var save = g.Save(); g.ClipPath(body, SKClipOperation.Intersect, false);
        var r = rc * 0.8f;
        using (var path = new SKPath())
        {
            path.ArcTo(R(inset, top, 2 * r, 2 * r), 270, -90, false);
            var y0 = top + r; var k = (bottom - y0) * 0.33f;
            path.LineTo(inset, y0); path.CubicTo(inset - bulge, y0 + k, inset - bulge, bottom - k, inset, bottom);
            // GDI+ LinearGradientBrush tiles (WrapMode.Tile) beyond its two points
            using var lg = SKShader.CreateLinearGradient(new SKPoint(0, top), new SKPoint(0, bottom), [SKColors.White.WithAlpha((byte)a1), SKColors.White.WithAlpha(0)], null, SKShaderTileMode.Repeat);
            using var pen = Stroke(SKColors.White, 2.1f * sc, SKStrokeCap.Round); pen.Shader = lg;
            g.DrawPath(path, pen);
        }
        if (lineOnly) { g.RestoreToCount(save); return; }
        using (var glint = Fill(SKColors.White.WithAlpha((byte)(int)Math.Clamp(150 * strength, 0, 255))))
            g.DrawOval(R(inset + r * 1.15f, top - 0.6f * sc, 7.5f * sc, 2.4f * sc), glint);
        var sheenW = Math.Min(fr.W - rc * 2, 120 * sc);
        if (sheenW > 10 * sc)
        {
            using var sheen = SKShader.CreateLinearGradient(new SKPoint(rc, 0), new SKPoint(rc + sheenW, 0), [SKColors.White.WithAlpha((byte)(int)(44 * strength)), SKColors.White.WithAlpha(0)], null, SKShaderTileMode.Repeat);
            using var pen2 = Stroke(SKColors.White, 1.4f * sc, SKStrokeCap.Round); pen2.Shader = sheen;
            g.DrawLine(rc + 3 * sc, fr.F + 1.6f * sc, rc + sheenW, fr.F + 1.6f * sc, pen2);
        }
        g.RestoreToCount(save);
    }

    private static SKColor Rgb(int rgb) => new((byte)((rgb >> 16) & 255), (byte)((rgb >> 8) & 255), (byte)(rgb & 255), 255);

    /// A provider's own colour: its brand colour, the colour-blind safe counterpart, or a grey in mono mode.
    private static SKColor Brand(string id, Look look) =>
        look.Mono ? (id == "claude" ? new SKColor(0xF2, 0xF2, 0xF2) : new SKColor(0xB4, 0xB4, 0xBC))
                  : Rgb(look.Safe ? ProviderView.SafeOf(ProviderView.DefaultTint(id, 0)) : ProviderView.DefaultTint(id, 0));

    /// GDI+ Color.FromArgb(alpha, color): the colour with its alpha replaced.
    private static SKColor A(int alpha, SKColor c) => c.WithAlpha((byte)alpha);

    private static SKColor Al(SKColor c, int alpha) => alpha >= 255 ? c : c.WithAlpha((byte)(c.Alpha * alpha / 255));

    /// The gauge of one provider (see Painter.DrawRing).
    private static void DrawRing(SKCanvas g, Metrics m, SKPoint c, ProviderUsage u, SKColor accent, bool showRemaining, int alpha, float lines, Look look, Halo halo)
    {
        var s = m.Scale; var primary = u.Primary; var stale = u.Status is not ProviderStatus.Ok;
        var shown = u.Shown.Take(ProviderView.MaxSmall).ToList(); var n = Math.Max(1, shown.Count);
        var r = ProviderView.RingR(n) * s; var stroke = ProviderView.RingStroke * s;
        SKColor Tint(UsageWindow w, int i)
        {
            if (look.Mono) return i == 0 ? accent : new SKColor((byte)(i == 1 ? 0xB4 : 0x8A), (byte)(i == 1 ? 0xB4 : 0x8A), (byte)(i == 1 ? 0xBC : 0x92));
            return u.Tints is { } t && t.TryGetValue(w.Id, out var rgb) ? Rgb(look.Safe ? ProviderView.SafeOf(rgb) : rgb) : accent;
        }
        for (var i = 0; i < n; i++)
        {
            var rr = (ProviderView.RingBase + i * ProviderView.RingPitch) * s;
            var rect = R(c.X - rr, c.Y - rr, 2 * rr, 2 * rr);
            using (var track = Stroke(Al(Track, alpha), stroke)) g.DrawOval(rect, track);
            if (i >= shown.Count) continue;
            var w = shown[i]; var fraction = (showRemaining ? w.Remaining : w.Used) / 100.0;
            var color = w.Remaining < 15 ? Low : Tint(w, i);
            if (stale) color = A(175, color);
            if (fraction <= 0.004) continue;
            using var pen = Stroke(Al(color, alpha), stroke, SKStrokeCap.Round);
            var safeLow = look.Safe && w.Remaining < 15;
            // GDI+ DashPattern [0.9, 1.5] (times the width) with DashCap.Round keeps each rounded dash inside its 0.9 widths, so a
            // dash reads as a dot. Skia adds round caps beyond each dash; so: near-zero dashes (dots of the pen's width) every 2.4
            // widths, shifted so each dot sits in the middle of where the GDI+ dash is.
            using var dash = safeLow ? SKPathEffect.CreateDash([0.01f * stroke, 2.39f * stroke], 2.4f * stroke - 0.445f * stroke) : null;
            if (dash is not null) pen.PathEffect = dash;
            g.DrawArc(rect, -90, (float)Math.Min(359.9, 360 * (safeLow ? Math.Max(fraction, 0.12) : fraction)), false, pen);
        }
        var glyph = Al(stale ? A(150, SKColors.White) : SKColors.White, alpha); const float gk = 1f;
        if (u.Id == "claude") DrawBurst(g, c, 10.5f * s * gk, glyph); else DrawBlossom(g, c, 11.5f * s * gk, glyph);

        void Note(SKRect text)
        {
            // for the settings preview: where this gauge and its text ended up, in the surface's own pixels (the world transform,
            // without the half-pixel shift every transform here carries)
            if (_probe is not { } list || list.Any(h => h.Id == u.Id)) return;
            var world = SKMatrix.Concat(PixelOffsetInverse, g.TotalMatrix);
            var p0 = world.MapPoint(c); var p1 = world.MapPoint(new SKPoint(c.X + r + stroke / 2, c.Y));
            var p2 = world.MapPoint(new SKPoint(text.Left, text.Top)); var p3 = world.MapPoint(new SKPoint(text.Right, text.Bottom));
            list.Add(new SmallHit(u.Id, p0.X, p0.Y, Math.Abs(p1.X - p0.X), text.Width <= 0 ? default : new Area(p2.X, p2.Y, p3.X - p2.X, p3.Y - p2.Y)));
        }
        if (!look.Numbers) { Note(SKRect.Empty); return; }      // rings only
        string Mark(UsageWindow w, string text) => look.Safe && w.Remaining < 15 ? text + "!" : text;
        var place = m.Place;
        var gap = r + (ProviderView.RingStroke / 2 + ProviderView.TextGap) * s; var startX = c.X + gap; var endX = c.X - gap;
        var th = ProviderView.TextH(shown.Count) * s;
        if (primary is null)
        {
            var word = Format.NoData(u); var dash = word == "-";
            using var font = Fonts.Bold((dash ? 18 : 13) * s);
            var ink = Al(dash || u.Status == ProviderStatus.Loading ? A(185, SKColors.White) : new SKColor(0xFF, 0xB0, 0x4D), alpha);
            var at = place switch { TextPlace.Below => new SKPoint(c.X, c.Y + r + 8 * s), TextPlace.Above => new SKPoint(c.X, c.Y - r - 30 * s), TextPlace.Right => new SKPoint(startX, c.Y - 12 * s), _ => new SKPoint(endX, c.Y - 12 * s) };
            if (!dash) at.Y += 4 * s;
            Text(g, word, font, ink, at.X, at.Y, place == TextPlace.Right ? Align.Near : place == TextPlace.Left ? Align.Far : Align.Center, false, halo);
            Note(SKRect.Empty);
            return;
        }
        var textAlpha = (int)(alpha * lines);
        if (textAlpha <= 3 && _probe is null) return;      // no text shows, and nobody asks where it would be
        using var value = Fonts.Bold(17 * s);
        float nameW = 0, numberW = 0;
        using (var probe = Fonts.Semi(15f * s))
            foreach (var w in shown)
            {
                nameW = Math.Max(nameW, Fonts.Width(probe, w.Label, false));
                numberW = Math.Max(numberW, Fonts.Width(value, Mark(w, Format.Value(w, showRemaining)), false));
            }
        var half = look.Names ? Math.Min(ProviderView.NamedTextW * s / 2, (nameW + 7 * s + numberW) / 2) : numberW / 2;
        var cxText = place switch { TextPlace.Right => startX + half, TextPlace.Left => endX - half, _ => c.X };
        var y = place switch { TextPlace.Below => c.Y + r + 6 * s, TextPlace.Above => c.Y - r - 5 * s - th, _ => c.Y - shown.Count * 9 * s - 2 * s };
        Note(R(cxText - half, y, 2 * half, th));
        alpha = textAlpha; if (alpha <= 3) return;
        var brush = Al(stale ? A(185, SKColors.White) : SKColors.White, alpha);
        var grey = Al(new SKColor(0xB4, 0xB4, 0xBC, (byte)(stale ? 200 : 255)), alpha);
        for (var i = 0; i < shown.Count; i++)
        {
            var w = shown[i];
            var text = Mark(w, Format.Value(w, showRemaining));
            var number = Al(A(stale ? 210 : 255, w.Remaining < 15 ? Low : Tint(w, i)), alpha);
            if (!look.Names)
            {
                if (place == TextPlace.Right) Text(g, text, value, number, startX, y, Align.Near, false, halo);
                else if (place == TextPlace.Left) Text(g, text, value, number, endX, y, Align.Far, false, halo);
                else Text(g, text, value, number, c.X, y, Align.Center, false, halo);
                y += 18 * s; continue;
            }
            var room = 2 * half - numberW - 7 * s;
            var size = 15f * s;
            var name = w.Label;
            var own = Fonts.Width(value, text, false);
            using (var probe = Fonts.Semi(size))
            {
                var lw = Fonts.Width(probe, name, false);
                if (lw > room + 0.5f && own < numberW) room += numberW - own;
                if (lw > room + 0.5f && lw > 0) size = Math.Max(11.5f * s, size * room / lw);
            }
            using var label = Fonts.Semi(size);
            while (name.Length > 2 && Fonts.Width(label, name, false) > room + 0.5f) name = name[..^1];
            var split = cxText - half + room;
            Text(g, name, label, ReferenceEquals(w, primary) ? brush : grey, split, y + (17 * s - size) * 0.62f, Align.Far, false, halo);
            Text(g, text, value, number, split + 7 * s, y, Align.Near, false, halo);
            y += 18 * s;
        }
    }

    // The provider marks are drawn in the style of each service's logo so they are recognised at a glance (not the official artwork).

    private static void DrawBurst(SKCanvas g, SKPoint c, float radius, SKColor color)
    {
        using var pen = Stroke(color, Math.Max(1.8f, radius / 4.2f), SKStrokeCap.Round);
        for (var i = 0; i < 12; i++)
        {
            var a = i * Math.PI / 6; var inner = radius * 0.28f; var outer = i % 2 == 0 ? radius : radius * 0.78f;
            g.DrawLine(c.X + (float)Math.Cos(a) * inner, c.Y + (float)Math.Sin(a) * inner, c.X + (float)Math.Cos(a) * outer, c.Y + (float)Math.Sin(a) * outer, pen);
        }
    }

    /// Six interlaced loops, a blossom in the style of OpenAI's mark, for Codex.
    private static void DrawBlossom(SKCanvas g, SKPoint c, float r, SKColor color)
    {
        using var pen = Stroke(color, Math.Max(1.7f, r / 6f), SKStrokeCap.Butt, SKStrokeJoin.Round);
        var state = g.Save();
        g.Translate(c.X, c.Y);
        for (var i = 0; i < 6; i++)
        {
            g.RotateDegrees(60);
            g.DrawOval(R(-r * 0.30f, -r * 0.98f, r * 0.60f, r * 1.10f), pen);
        }
        g.RestoreToCount(state);
    }

    /// Shared circular arrow for refresh actions and reset countdowns. The GDI+ pen has a round start cap and a flat end cap;
    /// Skia has one cap per paint, so the stroke is outlined with flat caps and joined with the round cap's disc before filling
    /// (one shape: no double blending where they overlap, as in GDI+'s widened path).
    public static void DrawRefreshIcon(SKCanvas g, SKPoint c, float r, SKColor color)
    {
        const float start = -40, sweep = 290;
        var width = Math.Max(1.3f, r / 3.4f);
        using var fill = Fill(color);
        using (var arc = new SKPath())
        using (var pen = Stroke(color, width))
        using (var outline = new SKPath())
        using (var cap = new SKPath())
        {
            arc.AddArc(R(c.X - r, c.Y - r, 2 * r, 2 * r), start, sweep);
            pen.GetFillPath(arc, outline);
            var s0 = start * Math.PI / 180;
            cap.AddCircle(c.X + (float)Math.Cos(s0) * r, c.Y + (float)Math.Sin(s0) * r, width / 2);
            using var stroke = outline.Op(cap, SKPathOp.Union) ?? outline;
            g.DrawPath(stroke, fill);
        }
        var a = (start + sweep) * Math.PI / 180; var p = new SKPoint(c.X + (float)Math.Cos(a) * r, c.Y + (float)Math.Sin(a) * r);
        var tan = new SKPoint(-(float)Math.Sin(a), (float)Math.Cos(a)); var rad = new SKPoint((float)Math.Cos(a), (float)Math.Sin(a));
        using var tri = new SKPath();
        tri.AddPoly([new SKPoint(p.X + tan.X * r * 0.95f, p.Y + tan.Y * r * 0.95f), new SKPoint(p.X + rad.X * r * 0.75f, p.Y + rad.Y * r * 0.75f), new SKPoint(p.X - rad.X * r * 0.75f, p.Y - rad.Y * r * 0.75f)], true);
        g.DrawPath(tri, fill);
    }

    /// The gear: outline style, white on the black disc.
    private static void DrawGear(SKCanvas g, SKPoint c, float outer, float scale, int alpha)
    {
        var inner = outer * 0.80f; var pts = new List<SKPoint>();
        for (var i = 0; i < 6; i++)
            foreach (var (deg, radius) in new[] { (-19.0, inner), (-11.0, outer), (11.0, outer), (19.0, inner) })
            {
                var a = (i * 60 + deg - 90) * Math.PI / 180;
                pts.Add(new SKPoint(c.X + (float)(Math.Cos(a) * radius), c.Y + (float)(Math.Sin(a) * radius)));
            }
        using var pen = Stroke(A(alpha, SKColors.White), 2.2f * scale, SKStrokeCap.Round, SKStrokeJoin.Round);
        using (var poly = new SKPath()) { poly.AddPoly([.. pts], true); g.DrawPath(poly, pen); }
        var hole = outer * 0.36f; g.DrawOval(R(c.X - hole, c.Y - hole, 2 * hole, 2 * hole), pen);
    }

    private static void DrawDetails(SKCanvas g, Metrics m, SKRect area, ProviderUsage u, SKColor accent, bool showRemaining, DateTimeOffset now, int alpha, string? forecast, Halo halo)
    {
        var s = m.Scale;
        using var name = Fonts.Bold(18 * s); using var label = Fonts.Semi(15 * s); using var caption = Fonts.Bold(14 * s); using var note = Fonts.Semi(14 * s);
        var value = name; var reset = label;
        var white = A(alpha, SKColors.White);
        var grey = new SKColor(0xCC, 0xCC, 0xD4, (byte)alpha);
        var dim = new SKColor(0xA6, 0xA6, 0xAE, (byte)alpha);
        var warn = new SKColor(0xFF, 0xB0, 0x4D, (byte)alpha);
        var accentBrush = A(alpha, accent);

        var (headline, hint) = Format.Status(u);
        var lines = 1 + u.Listed.Count + (forecast is null ? 0 : 1) + (headline.Length > 0 ? 1 : 0) + (hint.Length > 0 ? 1 : 0);
        var lineH = Math.Min(21.5f * s, (area.Height - 8 * s) / lines); var x = area.Left; var y = area.Top + (area.Height - lines * lineH) / 2 - 2 * s;
        var colValue = x + 56 * s; var edge = area.Right;

        var mid = (area.Left + area.Right) / 2;
        Text(g, u.Name, name, accentBrush, mid, y, Align.Center, true, halo); y += lineH;
        var resetW = Math.Max(Fonts.Width(reset, "23h 59m", true), Fonts.Width(reset, Format.NotStarted, true));
        foreach (var win in u.Listed)
        {
            var low = win.Remaining < 15;
            var text = Format.Value(win, showRemaining);
            Text(g, win.Label, label, grey, x, y + 1.5f * s, Align.Near, true, halo);
            Text(g, text, value, low ? warn : white, colValue, y - 1 * s, Align.Near, true, halo);
            var w = Fonts.Width(value, text, true);
            var resetText = Format.Reset(win, now);
            var rw = resetText.Length > 0 ? Math.Max(resetW, Fonts.Width(reset, resetText, true)) + 20 * s : 0f;
            var word = Format.Caption(showRemaining);
            if (colValue + w + 4 * s + Fonts.Width(caption, word, true) <= edge - rw)
                Text(g, word, caption, dim, colValue + w + 4 * s, y + 2 * s, Align.Near, true, halo);
            if (resetText.Length > 0)
            {
                rw -= 20 * s;
                Text(g, resetText, reset, grey, edge - rw, y + 1.5f * s, Align.Near, true, halo);
                DrawRefreshIcon(g, new SKPoint(edge - rw - 11 * s, y + 11f * s), 5.4f * s, new SKColor(0xA6, 0xA6, 0xAE, (byte)alpha));
            }
            y += lineH;
        }
        if (forecast is not null) { Text(g, forecast, note, warn, mid, y, Align.Center, true, halo); y += lineH; }
        if (headline.Length > 0) { Text(g, headline, note, warn, mid, y, Align.Center, true, halo); y += lineH; }
        if (hint.Length > 0) Text(g, hint, note, dim, mid, y, Align.Center, true, halo);
    }

    /// The tray icon: two concentric rings (the one with less left outside), in the brand colours (see Painter.TrayRings).
    public static SKBitmap TrayRings(IReadOnlyList<ProviderUsage> usage, bool showRemaining, int size, bool mono, bool safe = false)
    {
        var bmp = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var g = new SKCanvas(bmp);
        g.Clear(SKColors.Transparent); SetT(g, SKMatrix.Identity);
        using (var disc = Fill(new SKColor(0x0A, 0x0A, 0x0C, 0xE6))) g.DrawOval(R(0.5f, 0.5f, size - 1f, size - 1f), disc);
        var rings = usage.Where(u => u.Primary is not null).OrderBy(u => u.Primary!.Remaining).Take(2).ToList();
        var stroke = Math.Max(2f, size / 5.4f);
        for (var i = 0; i < 2; i++)
        {
            var inset = stroke / 2 + 1.2f + i * (stroke + 1.2f); var rect = R(inset, inset, size - 2 * inset, size - 2 * inset);
            if (rect.Width < 3) break;
            using (var track = Stroke(new SKColor(0x58, 0x58, 0x62), stroke)) g.DrawOval(rect, track);
            if (i >= rings.Count) continue;
            var u = rings[i]; var p = u.Primary!; var fraction = (showRemaining ? p.Remaining : p.Used) / 100.0;
            if (fraction <= 0.01) continue;
            var color = p.Remaining < 15 ? Low : mono ? SKColors.White : Brand(u.Id, new Look(1f, false, Safe: safe));
            using var pen = Stroke(color, stroke);
            g.DrawArc(rect, -90, (float)Math.Min(359.9, 360 * fraction), false, pen);
        }
        return bmp;
    }
}
