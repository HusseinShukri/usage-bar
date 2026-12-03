using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using UsageBar.Core;

namespace UsageBar;

/// Draws the live preview into the settings window's box (unscaled units; `scale` is the pixels per unit of the surface) and says where
/// each gauge and its text ended up, in the same units.
/// `bar`: where the bar's body is.
internal delegate IReadOnlyList<SmallHit> PreviewPainter(Graphics g, Area box, float scale, out Area bar);

/// What the preview is showing right now, shared between the window (pointer) and the painter (highlights).
internal sealed class PreviewState
{
    public PreviewPainter? Paint;
    public IReadOnlyList<SmallHit> Hits = [];
    public Area Bar;                                 // the bar's body in the preview
    public Func<Side>? Side;                         // the edge it is on: the size handle sits on the opposite edge of the body
    public Func<TextPlace>? Place;                   // where the text is: the x on each gauge sits at the corner away from it
    public (string Kind, string Id)? Hot, Grab;      // under the pointer, and being dragged
}

/// The settings window: dark and rounded, next to the bar and drawn like it, with a live preview of the bar and two tabs.
/// It closes when it loses focus or on Esc.
internal sealed class SettingsPanel
{
    private const string ClassName = "UsageBarPanel";
    private readonly PreviewState _preview = new();
    private readonly Func<Side>? _side;       // the edge the bar is on: decides which corner of the preview holds the "+ provider" pills
    private IReadOnlyList<SmallHit> _grabHits = [];
    private int _grabSize; private float _grabDepth; private Side? _asked;      // a drag of the size handle: the size and the bar's thickness when it began; a drag of the bar: the edge last asked for
    private Side Docked => _side?.Invoke() ?? Side.Right;
    private (string Kind, string Id)? PreviewHit(float x, float y) => ProviderView.HitAt(_preview.Hits, _preview.Bar, Docked, x, y, badges: _model.Place);
    private (float X, float Y) _grabAt; private bool _grabMoved;     // where the press began, and whether the pointer left that spot (else it is a click)

    public float HeightUnits() => Layout().Height;
    private const float PanelWidth = PanelLayout.Width;
    private (IReadOnlyList<Control> Controls, float Height) Layout() => PanelLayout.Build(_model.Providers(), _picker, Docked, _model.Tab, _model.Update, PreviewUnits());

    /// For looks checks and measurements: USAGEBAR_PREVIEW=<units> sets the preview's height whatever the screen.
    internal static float? PreviewAsked() =>
        float.TryParse(Environment.GetEnvironmentVariable("USAGEBAR_PREVIEW"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var asked)
            ? Math.Clamp(asked, 120, 600) : null;

    /// How tall the preview is on this screen (PanelLayout.PreviewFor): the small one until the screen is known.
    private float PreviewUnits()
    {
        if (PreviewAsked() is { } asked) return asked;
        if (_work.Bottom <= _work.Top) return PanelLayout.PreviewH;
        var providers = _model.Providers();
        var tallest = Math.Max(PanelLayout.Build(providers, null, Docked, 0, _model.Update).Height, PanelLayout.Build(providers, null, Docked, 1, _model.Update).Height);
        return PanelLayout.PreviewFor((_work.Bottom - _work.Top) / _dpiScale, tallest);
    }
    private const nuint TimerHover = 1;

    private readonly WndProc _proc;
    private readonly SettingsModel _model;
    private readonly Action<string> _changed;
    private IReadOnlyList<Control> _controls;
    private float _height;
    private RECT _work;
    private nint _hwnd;
    private float _scale = 1f, _dpiScale = 1f;

    private float FitScale() => Math.Min(_dpiScale, Math.Min((_work.Bottom - _work.Top) / _height, (_work.Right - _work.Left) / PanelWidth));
    private string? _hover, _drag, _picker;   // _picker: the colour dot whose choices are open
    private bool _activated;

    public SettingsPanel(SettingsModel model, Action<string> changed, PreviewPainter? preview = null, Func<Side>? side = null)
    {
        _model = model; _changed = changed; _proc = WindowProc; _preview.Paint = preview; _side = side; _preview.Place = () => model.Place; _preview.Side = side;
        (_controls, _height) = Layout();
    }

    public bool IsOpen => _hwnd != 0 && Native.IsWindowVisible(_hwnd);

    public void Toggle(int anchorRight, int anchorCenterY, RECT work, uint dpi)
    {
        if (IsOpen) { Hide(); return; }
        _dpiScale = (dpi == 0 ? 96 : dpi) / 96f;
        _picker = null; _preview.Hot = _preview.Grab = null; _work = work; (_controls, _height) = Layout();   // the providers and limits known right now; the screen decides the preview's height
        _scale = FitScale();   // a long panel shrinks rather than run off a small screen
        Ensure();
        var w = (int)Math.Ceiling(PanelWidth * _scale); var h = (int)Math.Ceiling(_height * _scale);
        var x = Math.Clamp(anchorRight - w, work.Left, Math.Max(work.Left, work.Right - w));
        var y = Math.Clamp(anchorCenterY - h / 2, work.Top, Math.Max(work.Top, work.Bottom - h));
        _activated = false; _hover = null; _drag = null;
        Render(x, y);
        Native.ShowWindow(_hwnd, 5 /* SW_SHOW */);
        Native.SetForegroundWindow(_hwnd);
        StayInFront();
        Native.SetTimer(_hwnd, TimerHover, 120, 0);
    }

    /// Puts this window in front of every other always-on-top window, the bar included, without taking the focus. The bar puts itself
    /// back on top every couple of seconds; wherever the two overlap, this window must be the one in front.
    public void StayInFront() { if (IsOpen) Native.SetWindowPos(_hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 /* NOSIZE|NOMOVE|NOACTIVATE */); }

    public void Hide()
    {
        if (_hwnd == 0) return;
        Native.KillTimer(_hwnd, TimerHover);
        if (_drag is not null || _preview.Grab is not null) { Native.ReleaseCapture(); _drag = null; _preview.Grab = null; }
        Native.ShowWindow(_hwnd, 0);
        FreeSurface(); PanelPainter.Release(); _paintedAt = 0;
        _changed("saved");
    }

    public void Destroy() { FreeSurface(); PanelPainter.Release(); if (_hwnd != 0) Native.DestroyWindow(_hwnd); _hwnd = 0; }

    private void Ensure()
    {
        if (_hwnd != 0) return;
        var wc = new WNDCLASSEXW
        {
            Size = (uint)Marshal.SizeOf<WNDCLASSEXW>(), Style = 0, WndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            Instance = Native.GetModuleHandleW(null), Cursor = Native.LoadCursorW(0, 32512), ClassName = ClassName,
        };
        Native.RegisterClassExW(ref wc);
        _hwnd = Native.CreateWindowExW((uint)(Native.WS_EX_LAYERED | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW), ClassName, "Usage Bar Settings",
            0x80000000 /* WS_POPUP */, 0, 0, 0, 0, 0, 0, wc.Instance, 0);
    }

    /// One failed message (a paint, a timer tick, a click) must not close the app: it is written to the crash log and the window carries on.
    private nint WindowProc(nint hwnd, uint msg, nuint wparam, nint lparam)
    {
        try { return Handle(hwnd, msg, wparam, lparam); }
        catch (Exception e)
        {
            Program.Log($"settings window, message 0x{msg:X}", e);
            return Native.DefWindowProcW(hwnd, msg, wparam, lparam);
        }
    }

    private nint Handle(nint hwnd, uint msg, nuint wparam, nint lparam)
    {
        switch (msg)
        {
            case Native.WM_ACTIVATE:
                if ((wparam & 0xFFFF) == 0) { if (_activated) Hide(); } else _activated = true;
                return 0;
            case Native.WM_CLOSE: Hide(); return 0;   // reusable window, just like Escape
            case Native.WM_KEYDOWN: if (wparam == 0x1B) Hide(); return 0;
            case Native.WM_MOUSEMOVE: OnMove(lparam); return 0;
            case Native.WM_LBUTTONDOWN: OnDown(lparam); return 0;
            case Native.WM_LBUTTONUP: OnUp(); return 0;
            case Native.WM_TIMER: ClearStaleHover(); return 0;
        }
        return Native.DefWindowProcW(hwnd, msg, wparam, lparam);
    }

    private (float X, float Y) Units(nint lparam) => ((short)(lparam & 0xFFFF) / _scale, (short)((lparam >> 16) & 0xFFFF) / _scale);

    private void OnMove(nint lparam)
    {
        var (x, y) = Units(lparam);
        if (_drag is not null) { SetSlider(_drag, x); return; }
        if (_preview.Grab is { } grab)
        {
            if (Math.Abs(x - _grabAt.X) + Math.Abs(y - _grabAt.Y) > 4) _grabMoved = true;
            if (_grabMoved) DragInPreview(grab, x, y);
            return;
        }
        var c = PanelLayout.HitControl(_controls, x, y);
        var id = c is not null && PanelPainter.PaintsHover(c.Kind) ? c.Id : null;
        var hot = c?.Kind == ControlKind.Preview ? PreviewHit(x, y) : null;
        if (id != _hover || hot != _preview.Hot) { var was = _hover; var box = hot != _preview.Hot ? "preview" : null; _hover = id; _preview.Hot = hot; Redraw(was, id, box); }
    }

    private void OnDown(nint lparam)
    {
        var (x, y) = Units(lparam);
        if (PanelLayout.HitControl(_controls, x, y) is not { } c) return;
        var id = c.Id;
        switch (c.Kind)
        {
            case ControlKind.Slider: _drag = id; Native.SetCapture(_hwnd); SetSlider(id, x); break;
            case ControlKind.Preview:
                // Take hold of a gauge or its text. The positions are remembered as they are now: the order is decided against where the
                // gauges were when the drag began, so the deciding line does not move under the pointer.
                if (PreviewHit(x, y) is not { } hit) break;
                if (hit.Kind == "remove") { _model.Toggle("prov:" + hit.Id); _preview.Hot = null; _picker = null; _changed("prov:" + hit.Id); Relayout(); break; }
                _grabSize = (int)_model.Number("size"); _grabDepth = ProviderView.DepthAt(c.Bounds, Docked, x, y); _asked = null;
                _preview.Grab = hit; _preview.Hot = hit; _grabHits = _preview.Hits.ToList(); _grabAt = (x, y); _grabMoved = false; Native.SetCapture(_hwnd); Redraw("preview");
                break;
            case ControlKind.Chip or ControlKind.IconToggle or ControlKind.Add: _model.Toggle(id); _changed(id); Relayout(); break;
            case ControlKind.Segmented or ControlKind.Tiles:
                var index = PanelLayout.SegmentAt(c, x);
                if (index == _model.Index(id)) return;
                _model.SetIndex(id, index); _changed(id);
                if (id == "tab") { _picker = _hover = null; _preview.Hot = null; Relayout(); }
                else Redraw();
                break;
            case ControlKind.Swatch: _picker = _picker == id ? null : id; Relayout(); break;          // open or close this limit's colour choices
            case ControlKind.Pick: _model.Press(id); _picker = null; _changed(id); Relayout(); break;  // choose one, and close
            case ControlKind.Button:
                _model.Press(id); _changed(id);
                if (id == "exit") return;      // this window is gone
                Relayout(); break;
        }
    }

    /// The text follows the pointer round its gauge; a gauge takes the place in the order the pointer is at. Both apply at once, on the
    /// preview and on the real bar.
    private void DragInPreview((string Kind, string Id) grab, float x, float y)
    {
        var box = _controls.First(k => k.Kind == ControlKind.Preview).Bounds;
        if (grab.Kind == "size")
        {
            // the handle stays under the pointer: the bar is as thick as the pointer is far from its edge
            var size = ProviderView.SizeForDrag(_grabSize, _grabDepth, ProviderView.DepthAt(box, Docked, x, y));
            if (size == (int)_model.Number("size")) return;
            _model.SetNumber("size", size); _changed("size"); Redraw("size", "preview");
        }
        else if (grab.Kind == "bar")
        {
            // to the edge the pointer is nearest. Asked once per edge: the bar may refuse it (the taskbar's edge); then it stays where it
            // was, and so does the setting.
            var before = Docked;
            if (ProviderView.SideAt(box, x, y) is not { } side || side == before || side == _asked) return;
            _asked = side; _model.Side = side; _changed("side");
            if (Docked != side) { _model.Side = before; _changed("side"); }
            Relayout();
        }
        else if (grab.Kind == "text")
        {
            if (_preview.Hits.FirstOrDefault(h => h.Id == grab.Id) is not { } hit) return;
            float dx = x - hit.Cx, dy = y - hit.Cy;
            if (dx * dx + dy * dy < hit.R * hit.R * 0.8f) return;                  // on the gauge itself: no side to choose yet
            var place = ProviderView.PlaceFor(dx, dy);
            if (place == _model.Place) return;
            _model.Place = place; _changed("place"); Relayout();
        }
        else if (ProviderView.OrderIndexAt(_grabHits, x, y) is var index and >= 0 && _model.MoveTo(grab.Id, index)) { _changed("order"); Relayout(); }
    }

    private void OnUp()
    {
        if (_preview.Grab is { } grab)
        {
            _preview.Grab = null; Native.ReleaseCapture(); _changed("saved");
            // A click on a ring (pressed and let go without dragging): open that limit's colour choices under its provider.
            if (grab.Kind == "ring" && !_grabMoved && _grabHits.FirstOrDefault(h => h.Id == grab.Id) is { } hit && _model.RingKeys(grab.Id) is { Count: > 0 } keys)
            {
                var pick = $"color:{grab.Id}:{keys[ProviderView.RingIndexAt(hit, _grabAt.X, _grabAt.Y, keys.Count)]}";
                _picker = _picker == pick ? null : pick; Relayout(); return;
            }
            Redraw("preview"); return;
        }
        if (_drag is null) return;
        _drag = null; Native.ReleaseCapture(); _changed("saved"); Redraw();
    }

    private void SetSlider(string id, float x)
    {
        var c = _controls.First(k => k.Id == id);
        var value = PanelLayout.SliderValue(c, x);
        if (value == _model.Number(id)) return;
        _model.SetNumber(id, value); _changed(id);
        if (id == "opacity") Redraw(id); else Redraw(id, "preview");      // the preview draws the body solid, so opacity does not change it
    }

    private long _paintedAt;       // when the window was last painted (0: nothing new since the last tidy)

    private void ClearStaleHover()
    {
        // Half a second after the last repaint: collect what the repaints left behind (see BarWindow.Tidy). Never while a drag is on.
        if (_paintedAt != 0 && _drag is null && _preview.Grab is null && Environment.TickCount64 - _paintedAt > 500) { _paintedAt = 0; BarWindow.Tidy(); }
        // No leave messages are relied on: if the pointer is outside the window, nothing is highlighted.
        Native.GetCursorPos(out var p); Native.GetWindowRect(_hwnd, out var r);
        var inside = p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
        if (!inside && (_hover is not null || _preview.Hot is not null) && _drag is null && _preview.Grab is null) { var was = _hover; var hadHot = _preview.Hot is not null; _hover = null; _preview.Hot = null; Redraw(was, hadHot ? "preview" : null); }
    }

    /// Draws the window again. With ids, only those controls changed (a highlight moved, a slider's value): each is painted again
    /// on its own, which costs a fraction of the whole window. (Not one box round all of them: two controls far apart, such as a tile
    /// and the preview, would repaint nearly everything between them, 12 MB of working memory and 40 ms.) Without ids, everything.
    private void Redraw(params string?[] changed)
    {
        Native.GetWindowRect(_hwnd, out var r);
        if (changed.Length == 0) { Render(r.Left, r.Top); return; }
        var parts = _controls.Where(c => Array.IndexOf(changed, c.Id) >= 0).Select(c => c.Bounds).ToList();
        if (parts.Count > 0) Render(r.Left, r.Top, parts);        // else nothing that is on the window changed
    }

    /// After a click the list of providers and limits may have changed: lay the panel out again, keep it on the screen, and redraw.
    public void RefreshReadings() { if (IsOpen) Relayout(); }

    private void Relayout()
    {
        (_controls, _height) = Layout();
        _scale = FitScale();
        Native.GetWindowRect(_hwnd, out var r);
        var h = (int)Math.Ceiling(_height * _scale);
        var w = (int)Math.Ceiling(PanelWidth * _scale);
        Render(Math.Max(_work.Left, Math.Min(r.Left, _work.Right - w)), Math.Max(_work.Top, Math.Min(r.Top, _work.Bottom - h)));
    }

    // The picture of the window, kept while it is open so a small change only repaints its own part. Freed when the window closes.
    private nint _dc, _dib, _dibOld, _bits; private int _dibW, _dibH;

    private void FreeSurface()
    {
        if (_dc == 0) return;
        Native.SelectObject(_dc, _dibOld); Native.DeleteObject(_dib); Native.DeleteDC(_dc);
        _dc = _dib = _dibOld = _bits = 0; _dibW = _dibH = 0;
    }

    private void Render(int x, int y, IReadOnlyList<Area>? parts = null)
    {
        var w = (int)Math.Ceiling(PanelWidth * _scale); var h = (int)Math.Ceiling(_height * _scale);
        var screen = Native.GetDC(0);
        try
        {
            if (_dc == 0 || w != _dibW || h != _dibH)
            {
                FreeSurface(); parts = null;
                var header = new BITMAPINFOHEADER { Size = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), Width = w, Height = -h, Planes = 1, BitCount = 32 };
                _dc = Native.CreateCompatibleDC(screen); _dib = Native.CreateDIBSection(screen, ref header, 0, out _bits, 0, 0); _dibOld = Native.SelectObject(_dc, _dib);
                _dibW = w; _dibH = h;
            }
            // Always the same smooth rendering: a quick version that is later replaced by a different one makes the whole panel flicker while hovering.
            using (var bitmap = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _bits))
            using (var g = Graphics.FromImage(bitmap))
            {
                if (parts is not null) foreach (var p in parts) PanelPainter.DrawPart(g, _scale, _controls, _height, _model, _hover, _drag, w, h, PanelWidth, _preview, p);
                else PanelPainter.Draw(g, _scale, _controls, _height, _model, _hover, _drag, w, h, crisp: true, PanelWidth, _preview);
            }
            var pos = new POINT { X = x, Y = y }; var size = new SIZE { W = w, H = h }; var src = new POINT();
            var blend = new BLENDFUNCTION { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
            Native.UpdateLayeredWindow(_hwnd, screen, ref pos, ref size, _dc, ref src, 0, ref blend, 2);
            _paintedAt = Environment.TickCount64;
        }
        finally { Native.ReleaseDC(0, screen); }
    }

    /// Check for the part redraw: moves the highlight from control to control, repainting only the parts, and compares each result
    /// with a full repaint. Returns the largest difference in any colour channel of any pixel (0 = identical) and the cost of each way.
    public static string PartCheck(float scale, SettingsModel model, PreviewPainter preview)
    {
        var (controls, height) = PanelLayout.Build(model.Providers(), null, Side.Right, model.Tab, model.Update, PreviewAsked() ?? PanelLayout.PreviewH);
        const float width = PanelLayout.Width;
        int w = (int)Math.Ceiling(width * scale), h = (int)Math.Ceiling(height * scale);
        using var kept = new Bitmap(w, h, PixelFormat.Format32bppPArgb); using var full = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var state = new PreviewState { Paint = preview, Side = () => Side.Right };
        using var gk = Graphics.FromImage(kept); using var gf = Graphics.FromImage(full);
        PanelPainter.Draw(gk, scale, controls, height, model, null, null, w, h, crisp: true, width, state);
        int worst = 0, steps = 0; string? was = null; var where = ""; double partMs = 0, fullMs = 0;
        var ids = controls.Where(c => c.Kind is not (ControlKind.Title or ControlKind.Caption)).Select(c => c.Id).Append(null).ToList();
        foreach (var id in ids)
        {
            state.Hot = id == "preview" ? ("text", "claude") : null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            foreach (var c in controls)
            {
                if ((c.Id != id && c.Id != was) || (c.Kind != ControlKind.Preview && !PanelPainter.PaintsHover(c.Kind))) continue;
                gk.ResetTransform(); PanelPainter.DrawPart(gk, scale, controls, height, model, id, null, w, h, width, state, c.Bounds);
            }
            partMs += sw.Elapsed.TotalMilliseconds; sw.Restart();
            gf.ResetTransform(); PanelPainter.Draw(gf, scale, controls, height, model, id, null, w, h, crisp: true, width, state);
            fullMs += sw.Elapsed.TotalMilliseconds; steps++;
            var a = kept.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb); var b = full.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            unsafe
            {
                var pa = new ReadOnlySpan<byte>((void*)a.Scan0, a.Stride * h); var pb = new ReadOnlySpan<byte>((void*)b.Scan0, b.Stride * h);
                for (var i = 0; i < pa.Length; i++) { var d = Math.Abs(pa[i] - pb[i]); if (d > worst) { worst = d; where = $"{was ?? "none"}>{id ?? "none"} at {i / 4 % w},{i / 4 / w}"; } }
            }
            kept.UnlockBits(a); full.UnlockBits(b); was = id;
        }
        return FormattableString.Invariant($"{PanelLayout.Tabs[model.Tab]} tab {w}x{h}px, {steps} highlight moves: largest pixel difference {worst} ({where}); part {partMs / steps:0.0} ms, full {fullMs / steps:0.0} ms each");
    }

    /// Draws the panel to a PNG without any window (for looks checks).
    public static void Snapshot(string file, float scale, SettingsModel model, string? hover, string? picker, PreviewPainter preview, (string, string)? hot = null, Side side = Side.Right)
    {
        var (controls, height) = PanelLayout.Build(model.Providers(), picker, side, model.Tab, model.Update, PreviewAsked() ?? PanelLayout.PreviewH);
        const float width = PanelLayout.Width;
        int w = (int)Math.Ceiling(width * scale), h = (int)Math.Ceiling(height * scale);
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var state = new PreviewState { Paint = preview, Hot = hot, Place = () => model.Place, Side = () => side };
        using (var g = Graphics.FromImage(bitmap)) PanelPainter.Draw(g, scale, controls, height, model, hover, null, w, h, crisp: true, width, state);
        bitmap.Save(file, ImageFormat.Png);
        // where the gauges and their text are, in the window's units: for tests that drag them
        var (hx, hy) = ProviderView.HandleAt(state.Bar, side);
        File.WriteAllLines(Path.ChangeExtension(file, ".txt"), state.Hits.Select(k => FormattableString.Invariant($"{k.Id} ring {k.Cx:0.0} {k.Cy:0.0} {k.R:0.0} text {k.Text.X:0.0} {k.Text.Y:0.0} {k.Text.W:0.0} {k.Text.H:0.0}")).Append(FormattableString.Invariant($"bar {state.Bar.X:0.0} {state.Bar.Y:0.0} {state.Bar.W:0.0} {state.Bar.H:0.0} handle {hx:0.0} {hy:0.0}")));
    }
}
