namespace UsageBar.Desktop.Painting;

/// Work on raw premultiplied BGRA pixels (0xAARRGGBB as a little-endian uint, the same layout as GDI+'s PARGB DIB).
public static unsafe partial class SkiaPainter
{
    // Each thread reuses its two large native alpha buffers while they have enough capacity.
    // The column blur still allocates a temporary row of sums for each pass.
    [ThreadStatic] private static float* _a, _tmp;
    [ThreadStatic] private static int _room;

    /// Frees the work buffers at once. The smooth 3x redraw needs them nine times as big as a normal frame.
    public static void ReleaseBuffers()
    {
        if (_a != null) System.Runtime.InteropServices.NativeMemory.Free(_a);
        if (_tmp != null) System.Runtime.InteropServices.NativeMemory.Free(_tmp);
        _a = _tmp = null; _room = 0;
    }

    private static void Room(int n)
    {
        if (_room >= n) return;
        ReleaseBuffers();
        var room = n + n / 2;        // with room to spare: the canvas grows a little every frame while the bar opens
        _a = (float*)System.Runtime.InteropServices.NativeMemory.Alloc((nuint)room, sizeof(float));
        _tmp = (float*)System.Runtime.InteropServices.NativeMemory.Alloc((nuint)room, sizeof(float));
        _room = room;
    }

    /// Blur the alpha channel and threshold it: shapes that touch merge with a smooth neck, like liquid (see Painter.Liquify).
    private static void Liquify(uint* px, int w, int h, int radius, float opacity, int outline) => Liquify(px, w, 0, 0, w, h, radius, opacity, outline);

    /// The same for one box of the picture only (`stride`: the picture's width in pixels). Whatever was drawn must lie inside the box
    /// with twice the radius to spare; then the result is the same as for the whole picture, at the cost of the box alone.
    private static void Liquify(uint* px, int stride, int x0, int y0, int w, int h, int radius, float opacity, int outline)
    {
        var n = w * h;
        Room(n);
        var a = _a; var tmp = _tmp;
        {
            for (var y = 0; y < h; y++) { var row = px + (y0 + y) * stride + x0; var to = a + y * w; for (var x = 0; x < w; x++) to[x] = (row[x] >> 24) / 255f; }
            for (var pass = 0; pass < 2; pass++) { Box(a, tmp, w, h, radius, true); Box(tmp, a, w, h, radius, false); }
            float lineR = outline >> 16 & 255, lineG = outline >> 8 & 255, lineB = outline & 255, perW = 1f / w;
            for (var y = 0; y < h; y++)
            {
                var row = px + (y0 + y) * stride + x0; var from = a + y * w;
                uint full = (uint)Math.Max(1f, opacity * 255 + .5f), flat = full << 24;
                float light = 1f - (float)y / h;
                for (var i = 0; i < w; i++)
                {
                    if (from[i] >= .79f) { row[i] = flat; continue; }
                    if (from[i] <= .40f) { row[i] = 0; continue; }
                    var x = Math.Clamp((from[i] - 0.40f) / 0.20f, 0f, 1f);
                    var smooth = x * x * (3 - 2 * x); var value = smooth * opacity * 255 + 0.5f;
                    if (smooth > 0.5f && value < 1f) value = 1f;
                    uint alpha = (uint)value;
                    if (outline < 0 || alpha < 2) { row[i] = alpha << 24; continue; }
                    float gleam = (.32f - Math.Abs(i * perW - .3f)) * 3f * light; gleam = gleam < 0 ? 0 : gleam > .8f ? .8f : gleam;
                    float k = Math.Min((.79f - from[i]) * 4.6f, 1f) * alpha * (1f / 255);
                    row[i] = alpha << 24 | (uint)((lineR + gleam * (240 - lineR)) * k) << 16 | (uint)((lineG + gleam * (240 - lineG)) * k) << 8 | (uint)((lineB + gleam * (240 - lineB)) * k);
                }
            }
        }
    }

    /// One pass of a box blur along the rows or the columns; beyond an end the end value repeats (same sums in the same order).
    private static void Box(float* src, float* dst, int w, int h, int r, bool horizontal)
    {
        if (!horizontal) { BoxColumns(src, dst, w, h, r); return; }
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

    /// The column pass of Box, walking the picture row by row (memory order) with one running sum per column instead of column by
    /// column. Each column's sum gets the same values added in the same order as in Box, so the result is the same to the last bit;
    /// only the cache misses of striding down 2000-pixel columns are gone.
    private static void BoxColumns(float* src, float* dst, int w, int h, int r)
    {
        var inv = 1f / (2 * r + 1); var last = h - 1;
        var sums = (float*)System.Runtime.InteropServices.NativeMemory.AllocZeroed((nuint)w, sizeof(float));
        try
        {
            for (var k = -r; k <= r; k++) { var s = src + (k < 0 ? 0 : k > last ? last : k) * w; for (var x = 0; x < w; x++) sums[x] += s[x]; }
            for (var i = 0; i < h; i++)
            {
                var d = dst + i * w; for (var x = 0; x < w; x++) d[x] = sums[x] * inv;
                var add = i + r + 1; var drop = i - r;
                var sa = src + (add > last ? last : add) * w; var sd = src + (drop < 0 ? 0 : drop) * w;
                for (var x = 0; x < w; x++) sums[x] += sa[x] - sd[x];
            }
        }
        finally { System.Runtime.InteropServices.NativeMemory.Free(sums); }
    }

    // ---- the 3x supersample: shrink with a high-quality filter ---------------------------------------------------------------------
    // GDI+ DrawImage(HighQualityBicubic, PixelOffsetMode.HighQuality) shrinks with a bicubic kernel widened by the shrink factor.
    // Here the same: a separable Keys cubic (a = -0.5) stretched 3x, on premultiplied channels, with
    // transparent beyond the picture's edges. (Checked against the Windows frames: the bar's outermost column on the screen edge comes
    // out at alpha 236-239 there, which is exactly what this kernel gives with a transparent outside: 255 x (1 - 0.074) = 236.)

    private const int Taps = 11;                    // source offsets -5..5 around each output pixel's centre (the kernel is 0 at +-6)
    private static readonly float[] Weights = MakeWeights();

    private static float[] MakeWeights()
    {
        // Keys cubic with a = -0.5 (B = 0, C = 0.5): the classic "bicubic" GDI+ uses.
        static double Cubic(double x)
        {
            const double a = -0.5; x = Math.Abs(x);
            return x < 1 ? (a + 2) * x * x * x - (a + 3) * x * x + 1 : x < 2 ? a * x * x * x - 5 * a * x * x + 8 * a * x - 4 * a : 0;
        }
        var w = new double[Taps]; double sum = 0;
        for (var i = 0; i < Taps; i++) { w[i] = Cubic((i - 5) / 3.0); sum += w[i]; }
        return [.. w.Select(v => (float)(v / sum))];
    }

    /// Shrinks a 3x picture (bw x bh) into dst (w x h): output pixel i takes source pixels 3i+1-5 .. 3i+1+5 (those that exist).
    internal static void Shrink3(uint* src, int bw, int bh, uint* dst, int w, int h)
    {
        var n = w * bh * 4;
        Room(n);
        var tmp = _a;
        fixed (float* k = Weights)
        {
            // rows: bh x w, four premultiplied channels each
            for (var y = 0; y < bh; y++)
            {
                var row = src + y * bw; var to = tmp + y * w * 4;
                for (var x = 0; x < w; x++)
                {
                    float b = 0, g = 0, r = 0, a = 0; var c = 3 * x + 1;
                    for (var i = 0; i < Taps; i++)
                    {
                        var sx = c + i - 5; if (sx < 0 || sx >= bw) continue;      // outside the picture is transparent, as in GDI+
                        var p = row[sx]; var wt = k[i];
                        b += (p & 255) * wt; g += (p >> 8 & 255) * wt; r += (p >> 16 & 255) * wt; a += (p >> 24) * wt;
                    }
                    to[4 * x] = b; to[4 * x + 1] = g; to[4 * x + 2] = r; to[4 * x + 3] = a;
                }
            }
            // columns
            for (var y = 0; y < h; y++)
            {
                var c = 3 * y + 1; var outRow = dst + y * w;
                for (var x = 0; x < w; x++)
                {
                    float b = 0, g = 0, r = 0, a = 0;
                    for (var i = 0; i < Taps; i++)
                    {
                        var sy = c + i - 5; if (sy < 0 || sy >= bh) continue;
                        var p = tmp + (sy * w + x) * 4; var wt = k[i];
                        b += p[0] * wt; g += p[1] * wt; r += p[2] * wt; a += p[3] * wt;
                    }
                    var A = Clamp255(a);
                    outRow[x] = (uint)A << 24 | (uint)Math.Min(Clamp255(r), A) << 16 | (uint)Math.Min(Clamp255(g), A) << 8 | (uint)Math.Min(Clamp255(b), A);
                }
            }
        }
    }

    private static int Clamp255(float v) { var i = (int)(v + 0.5f); return i < 0 ? 0 : i > 255 ? 255 : i; }
}
