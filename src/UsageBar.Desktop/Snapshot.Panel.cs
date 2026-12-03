using System.Diagnostics;
using System.Globalization;
using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;

namespace UsageBar.Desktop;

/// The settings window, the drop and the tray icon without any window: ports of BarWindow.Snapshot ('panel', 'customize', 'drop',
/// 'tray'), SettingsPanel.Snapshot and SettingsPanel.PartCheck. Same file names and USAGEBAR_* switches as `UsageBar.exe --snapshot`.
internal static partial class Snapshot
{
    private static string? Env(string name) => Environment.GetEnvironmentVariable(name);

    /// Copy of SettingsPanel.PreviewAsked: USAGEBAR_PREVIEW=<units> sets the preview's height.
    private static float? PreviewAsked() =>
        float.TryParse(Env("USAGEBAR_PREVIEW"), NumberStyles.Float, CultureInfo.InvariantCulture, out var asked) ? Math.Clamp(asked, 120, 600) : null;

    private static SKBitmap NewBitmap(int w, int h)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        bmp.Erase(SKColors.Transparent);
        return bmp;
    }

    private static void SavePng(SKBitmap bmp, string file)
    {
        using var image = SKImage.FromBitmap(bmp);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(file);
        png.SaveTo(stream);
    }

    /// BarWindow.Snapshot for the variants that are not the docked bar. Returns false for any other variant.
    private static bool WritePanelOrDrop(string prefix, string variant, float scale)
    {
        if (variant is "panel" or "customize")
        {
            // USAGEBAR_SIDE, USAGEBAR_PLACE, USAGEBAR_NONAMES, USAGEBAR_SAFE, USAGEBAR_DATA and USAGEBAR_HOT ("text:claude", "ring:codex") choose what is shown
            var textMode = Env("USAGEBAR_NONAMES");
            var demo = new BarSettings { OpacityPercent = 80, SizePercent = 85, ColorBlindSafe = Env("USAGEBAR_SAFE") == "1", LimitNames = textMode is not ("1" or "2"), ShowNumbers = textMode != "2" };
            if (Enum.TryParse<TextPlace>(Env("USAGEBAR_PLACE"), true, out var place)) demo.TextPlace = place;
            demo.Normalize();
            if (Env("USAGEBAR_OUTLINE") == "off") demo.Outline = false;      // the settings pictures show the outline as a new user has it, unless asked not to
            if (Env("USAGEBAR_OFF") is { Length: > 0 } off) ProviderView.ToggleProvider(demo.Providers, off);     // a provider switched off, to show its "+" pill
            var shown = Demo.Data(Env("USAGEBAR_DATA") ?? "limits");
            var mixed = Env("USAGEBAR_MIX") == "1"; if (mixed) demo.ShowForecast = false;      // two of the four yes/no settings off, to show both states
            var model = new SettingsModel(demo, () => !mixed, _ => { }, () => shown);
            // Snapshot names: "panel" is the Behavior tab, "customize" is Look.
            var side = Enum.TryParse<Side>(Env("USAGEBAR_SIDE"), true, out var sd) ? sd : Side.Right;
            if (int.TryParse(Env("USAGEBAR_SIZE"), out var sizeAsked)) demo.SizePercent = sizeAsked;
            PreviewPainter paint = (SKCanvas g, Area box, float k, out Area bar) => SkiaPreview.PaintPreview(g, box, k, ProviderView.Select(shown, demo.Providers), demo, side, out bar);
            if (Env("USAGEBAR_PARTCHECK") == "1")
            {
                var checks = new List<string>();
                foreach (var tab in new[] { 1, 0 }) { demo.PanelTab = tab; checks.Add(PartCheck(scale, model, paint)); }
                File.WriteAllLines(prefix + "-partcheck.txt", checks);
                return true;
            }
            demo.PanelTab = variant == "panel" ? 1 : 0; model.Update = Env("USAGEBAR_UPDATE");
            (string, string)? hot = Env("USAGEBAR_HOT") is { } h && h.Split(':') is { Length: 2 } parts ? (parts[0], parts[1]) : null;
            PanelSnapshot(prefix + (variant == "panel" ? "-panel.png" : "-customize.png"), scale, model, variant == "panel" ? "forecast" : null, Env("USAGEBAR_PICKER"), paint, hot, side);
            return true;
        }
        if (variant == "drop")
        {
            var px = SkiaPainter.DropCanvas(scale);
            var frames = new (string Name, SkiaPainter.DropState State)[]
            {
                ("rest", new(0, 0, -1, Side.Left, true)), ("slow", new(-700, 200, -1, Side.Left, true)), ("fast", new(-3000, 900, -1, Side.Left, true)),
                ("up", new(400, -2600, -1, Side.Left, true)),
                ("splash05", new(0, 0, 0.05f, Side.Left, true)), ("splash20", new(0, 0, 0.2f, Side.Left, true)), ("splash40", new(0, 0, 0.4f, Side.Left, true)),
                ("splash60", new(0, 0, 0.6f, Side.Left, true)), ("splash80", new(0, 0, 0.8f, Side.Left, true)), ("splash98", new(0, 0, 0.98f, Side.Left, true)),
                ("top40", new(0, 0, 0.4f, Side.Top, false)), ("top95", new(0, 0, 0.95f, Side.Top, false)),
            };
            foreach (var (name, state) in frames)
            {
                using var drop = NewBitmap(px, px);
                SkiaPainter.DrawDrop(drop, scale, Demo.Data("ok"), true, SkiaPainter.Look.Default with { Outline = Outline() }, state, crisp: true);
                SavePng(drop, prefix + "-" + name + ".png");
            }
            return true;
        }
        if (variant == "tray")
        {
            foreach (var px in new[] { 16, 20, 24, 32, 48 })
            {
                using var icon = SkiaPainter.TrayRings(Demo.Data("ok"), true, px, false);
                SavePng(icon, $"{prefix}-tray{px}.png");
            }
            return true;
        }
        return false;
    }

    /// Port of SettingsPanel.Snapshot: draws the panel to a PNG and writes where the gauges, their text, the bar and its size handle
    /// are (window units) to a .txt file beside it.
    public static void PanelSnapshot(string file, float scale, SettingsModel model, string? hover, string? picker, PreviewPainter preview, (string, string)? hot = null, Side side = Side.Right)
    {
        var (controls, height) = PanelLayout.Build(model.Providers(), picker, side, model.Tab, model.Update, PreviewAsked() ?? PanelLayout.PreviewH);
        const float width = PanelLayout.Width;
        int w = (int)Math.Ceiling(width * scale), h = (int)Math.Ceiling(height * scale);
        using var bitmap = NewBitmap(w, h);
        var state = new PreviewState { Paint = preview, Hot = hot, Place = () => model.Place, Side = () => side };
        using (var g = new SKCanvas(bitmap)) SkiaPanelPainter.Draw(g, scale, controls, height, model, hover, null, w, h, crisp: true, width, state);
        SavePng(bitmap, file);
        var (hx, hy) = ProviderView.HandleAt(state.Bar, side);
        File.WriteAllLines(Path.ChangeExtension(file, ".txt"), state.Hits.Select(k => FormattableString.Invariant($"{k.Id} ring {k.Cx:0.0} {k.Cy:0.0} {k.R:0.0} text {k.Text.X:0.0} {k.Text.Y:0.0} {k.Text.W:0.0} {k.Text.H:0.0}")).Append(FormattableString.Invariant($"bar {state.Bar.X:0.0} {state.Bar.Y:0.0} {state.Bar.W:0.0} {state.Bar.H:0.0} handle {hx:0.0} {hy:0.0}")));
    }

    /// Port of SettingsPanel.PartCheck: moves the highlight from control to control, repainting only the parts, and compares each result
    /// with a full repaint. Returns the largest difference in any colour channel of any pixel (0 = identical) and the cost of each way.
    public static unsafe string PartCheck(float scale, SettingsModel model, PreviewPainter preview)
    {
        var (controls, height) = PanelLayout.Build(model.Providers(), null, Side.Right, model.Tab, model.Update, PreviewAsked() ?? PanelLayout.PreviewH);
        const float width = PanelLayout.Width;
        int w = (int)Math.Ceiling(width * scale), h = (int)Math.Ceiling(height * scale);
        using var kept = NewBitmap(w, h); using var full = NewBitmap(w, h);
        var state = new PreviewState { Paint = preview, Side = () => Side.Right };
        using var gk = new SKCanvas(kept); using var gf = new SKCanvas(full);
        SkiaPanelPainter.Draw(gk, scale, controls, height, model, null, null, w, h, crisp: true, width, state);
        int worst = 0, steps = 0; string? was = null; var where = ""; double partMs = 0, fullMs = 0;
        var ids = controls.Where(c => c.Kind is not (ControlKind.Title or ControlKind.Caption)).Select(c => c.Id).Append(null).ToList();
        foreach (var id in ids)
        {
            state.Hot = id == "preview" ? ("text", "claude") : null;
            var sw = Stopwatch.StartNew();
            foreach (var c in controls)
            {
                if ((c.Id != id && c.Id != was) || (c.Kind != ControlKind.Preview && !SkiaPanelPainter.PaintsHover(c.Kind))) continue;
                gk.ResetMatrix(); SkiaPanelPainter.DrawPart(gk, scale, controls, height, model, id, null, w, h, width, state, c.Bounds);
            }
            partMs += sw.Elapsed.TotalMilliseconds; sw.Restart();
            gf.ResetMatrix(); SkiaPanelPainter.Draw(gf, scale, controls, height, model, id, null, w, h, crisp: true, width, state);
            fullMs += sw.Elapsed.TotalMilliseconds; steps++;
            var pa = new ReadOnlySpan<byte>((void*)kept.GetPixels(), kept.RowBytes * h); var pb = new ReadOnlySpan<byte>((void*)full.GetPixels(), full.RowBytes * h);
            for (var i = 0; i < pa.Length; i++) { var d = Math.Abs(pa[i] - pb[i]); if (d > worst) { worst = d; where = $"{was ?? "none"}>{id ?? "none"} at {i / 4 % w},{i / 4 / w}"; } }
            was = id;
        }
        return FormattableString.Invariant($"{PanelLayout.Tabs[model.Tab]} tab {w}x{h}px, {steps} highlight moves: largest pixel difference {worst} ({where}); part {partMs / steps:0.0} ms, full {fullMs / steps:0.0} ms each");
    }
}
