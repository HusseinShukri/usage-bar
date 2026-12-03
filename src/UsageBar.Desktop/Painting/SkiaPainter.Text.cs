using SkiaSharp;

namespace UsageBar.Desktop.Painting;

/// Text, the port of TextPaint.cs: drawn as vector outlines (smooth, unhinted), with an optional soft dark halo behind it.
/// Layout follows GDI+ StringFormat.GenericTypographic at a point: no padding, the line's top at y (baseline = y + ascent), and
/// Near / Far / Center alignment about x by the advance width.
public static partial class SkiaPainter
{
    /// Alpha (0 to 255) and width of the dark halo behind text. Alpha up to 6 turns it off.
    internal readonly record struct Halo(int Alpha, float Width);

    internal enum Align { Near, Far, Center }

    /// `trailing`: whether trailing spaces count for the width (StringFormatFlags.MeasureTrailingSpaces).
    /// GDI+ GraphicsPath.AddString places the glyphs with the font's pair kerning ('kern' table) and aligns the kerned run, while
    /// MeasureString (used for all layout decisions, see Fonts.Width) does not kern. Both are reproduced here.
    internal static void Text(SKCanvas g, string text, SKFont font, SKColor color, float x, float y, Align align, bool trailing, Halo halo)
    {
        if (text.Length == 0) return;
        var glyphs = font.GetGlyphs(text);
        var advances = font.GetGlyphWidths(glyphs);
        var pen = new float[glyphs.Length];
        float run = 0;
        for (var i = 0; i < glyphs.Length; i++)
        {
            pen[i] = run; run += advances[i];
            if (i + 1 < glyphs.Length) run += Fonts.Kern(font, glyphs[i], glyphs[i + 1]);
        }
        var w = align == Align.Near ? 0f : trailing ? run : Kerned(text.TrimEnd(' ').Length);
        float Kerned(int chars) { if (chars == 0) return 0; var last = Math.Min(chars, glyphs.Length) - 1; return pen[last] + advances[last]; }
        var ox = align switch { Align.Far => x - w, Align.Center => x - w / 2, _ => x };
        font.GetFontMetrics(out var fm);
        var baseline = y - fm.Ascent;
        using var path = new SKPath();
        for (var i = 0; i < glyphs.Length; i++)
        {
            using var outline = font.GetGlyphPath(glyphs[i]);
            if (outline is not null) path.AddPath(outline, ox + pen[i], baseline);
        }
        if (halo.Alpha > 6)
        {
            using var haloPen = Stroke(new SKColor(0, 0, 0, (byte)halo.Alpha), Math.Max(1.5f, halo.Width), SKStrokeCap.Butt, SKStrokeJoin.Round);
            g.DrawPath(path, haloPen);
        }
        using var fill = Fill(color);
        g.DrawPath(path, fill);
    }

    /// One place that picks the faces: Segoe UI on Windows (as the GDI+ painter), else the first installed of a list of common
    /// sans families, else Skia's default. Resolved once; the typefaces are shared and never change.
    internal static class Fonts
    {
        private static readonly string[] Families = ["Segoe UI", "SF Pro Text", "Helvetica Neue", "Inter", "Noto Sans", "DejaVu Sans", "Liberation Sans"];
        private static readonly SKTypeface BoldFace = Resolve(SKFontStyle.Bold);
        private static readonly SKTypeface SemiFace = Resolve(new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));

        private static SKTypeface Resolve(SKFontStyle style)
        {
            var manager = SKFontManager.Default;
            foreach (var family in Families)
                if (manager.MatchFamily(family, style) is { } face) return face;
            return SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
        }

        /// GDI+ `new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel)`.
        public static SKFont Bold(float px) => Make(BoldFace, px);

        /// GDI+ `new Font("Segoe UI Semibold", px, FontStyle.Regular, GraphicsUnit.Pixel)`.
        public static SKFont Semi(float px) => Make(SemiFace, px);

        private static SKFont Make(SKTypeface face, float px) =>
            new(face, px) { Subpixel = true, LinearMetrics = true, Hinting = SKFontHinting.None, Edging = SKFontEdging.Antialias };

        /// The advance width, as GDI+ MeasureString with GenericTypographic gives it (unhinted, no kerning, no padding).
        public static float Width(SKFont font, string text, bool trailing)
        {
            if (!trailing) text = text.TrimEnd(' ');
            return text.Length == 0 ? 0 : font.MeasureText(text);
        }

        private static readonly Dictionary<uint, short> BoldKern = ReadKern(BoldFace), SemiKern = ReadKern(SemiFace);

        /// The kerning between two glyphs in pixels, from the face's 'kern' table (format 0, horizontal), as GDI+ applies it.
        public static float Kern(SKFont font, ushort left, ushort right)
        {
            var table = ReferenceEquals(font.Typeface, BoldFace) ? BoldKern : ReferenceEquals(font.Typeface, SemiFace) ? SemiKern : null;
            if (table is null || table.Count == 0 || !table.TryGetValue((uint)left << 16 | right, out var units)) return 0;
            return units * font.Size / font.Typeface.UnitsPerEm;
        }

        /// Reads the classic TrueType 'kern' table (version 0, format-0 subtables with horizontal kerning values). Faces without one
        /// (many macOS/Linux fonts keep kerning only in GPOS) get no kerning, as GDI+ would give them.
        private static Dictionary<uint, short> ReadKern(SKTypeface face)
        {
            var pairs = new Dictionary<uint, short>();
            const uint tag = 'k' << 24 | 'e' << 16 | 'r' << 8 | 'n';
            if (!face.TryGetTableData(tag, out var data) || data is null || data.Length < 4) return pairs;
            static int U16(byte[] d, int at) => d[at] << 8 | d[at + 1];
            if (U16(data, 0) != 0) return pairs;
            var count = U16(data, 2); var at = 4;
            for (var t = 0; t < count && at + 6 <= data.Length; t++)
            {
                var length = U16(data, at + 2); var coverage = U16(data, at + 4);
                var horizontal = (coverage & 1) != 0; var minimum = (coverage & 2) != 0; var cross = (coverage & 4) != 0; var format = coverage >> 8;
                if (format == 0 && horizontal && !minimum && !cross && at + 14 <= data.Length)
                {
                    var n = U16(data, at + 6);
                    for (var i = 0; i < n; i++)
                    {
                        var p = at + 14 + 6 * i; if (p + 6 > data.Length) break;
                        pairs[(uint)U16(data, p) << 16 | (uint)U16(data, p + 2)] = (short)U16(data, p + 4);
                    }
                }
                if (length <= 0) break;
                at += length;
            }
            return pairs;
        }
    }
}
