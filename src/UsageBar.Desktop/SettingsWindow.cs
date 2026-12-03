using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;

namespace UsageBar.Desktop;

/// The settings window, as on Windows (SettingsPanel.cs there): dark and rounded, beside the bar and drawn like it, with a live
/// preview of the bar and two tabs. The layout and the model are the shared ones (PanelLayout, SettingsModel); the picture is the
/// SkiaSharp port of the panel painter. It closes when it loses the focus or on Esc.
internal sealed class SettingsWindow : Window
{
    private readonly PreviewState _preview = new();
    private readonly SettingsModel _model;
    private readonly Action<string> _changed;
    private readonly Func<Side> _side;
    private readonly Picture _picture = new();
    private readonly DispatcherTimer _tidy;
    private IReadOnlyList<UsageBar.Core.Control> _controls;
    private float _height, _scale = 1f, _dpiScale = 1f;
    private PixelRect _work;
    private string? _hover, _drag, _picker;   // _picker: the colour dot whose choices are open
    private bool _activated, _closing;
    private IReadOnlyList<SmallHit> _grabHits = [];
    private int _grabSize; private float _grabDepth; private Side? _asked;
    private (float X, float Y) _grabAt; private bool _grabMoved;
    private SKBitmap? _frame;
    private WriteableBitmap? _bitmap;
    private long _paintedAt;

    private Side Docked => _side();
    private const float PanelWidth = PanelLayout.Width;

    public SettingsWindow(SettingsModel model, Action<string> changed, PreviewPainter preview, Func<Side> side)
    {
        _model = model; _changed = changed; _side = side;
        _preview.Paint = preview; _preview.Place = () => model.Place; _preview.Side = side;
        (_controls, _height) = Layout();
        Title = "Usage Bar Settings";
        Content = _picture;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Icon = AppIcon.Window();
        _picture.PointerMoved += (_, e) => Guard("settings move", () => OnMove(e));
        _picture.PointerPressed += (_, e) => Guard("settings press", () => OnDown(e));
        _picture.PointerReleased += (_, e) => Guard("settings release", () => OnUp(e));
        _picture.PointerExited += (_, _) => Guard("settings leave", ClearHover);
        _picture.PointerCaptureLost += (_, _) => Guard("settings capture", CancelGesture);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Guard("settings key", Hide); };
        Activated += (_, _) => _activated = true;
        Deactivated += (_, _) => Guard("settings focus", () => { if (_activated) Hide(); });
        ScalingChanged += (_, _) => Guard("settings backing scale", () => { if (IsVisible) Paint(); });
        Closing += (_, e) =>
        {
            if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) { _closing = true; Hide(); return; }
            if (!_closing) { e.Cancel = true; Hide(); } // an ordinary window-manager close only hides it
        };
        // Half a second after the last repaint: collect what the repaints left behind. Never while a drag is on.
        _tidy = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) =>
        {
            if (_paintedAt != 0 && _drag is null && _preview.Grab is null && Environment.TickCount64 - _paintedAt > 500) { _paintedAt = 0; GC.Collect(); }
        }) { IsEnabled = false };
    }

    private static void Guard(string where, Action action)
    {
        try { action(); }
        catch (Exception e) { Program.Log(where, e); }
    }

    public bool IsOpen => IsVisible;

    private (IReadOnlyList<UsageBar.Core.Control> Controls, float Height) Layout() =>
        PanelLayout.Build(_model.Providers(), _picker, Docked, _model.Tab, _model.Update, PreviewUnits());

    /// How tall the preview is on this screen (PanelLayout.PreviewFor): the small one until the screen is known.
    private float PreviewUnits()
    {
        if (_work.Height <= 0) return PanelLayout.PreviewH;
        var providers = _model.Providers();
        var tallest = Math.Max(PanelLayout.Build(providers, null, Docked, 0, _model.Update).Height, PanelLayout.Build(providers, null, Docked, 1, _model.Update).Height);
        return PanelLayout.PreviewFor(_work.Height / _dpiScale, tallest);
    }

    public float HeightUnits() => Layout().Height;

    /// A long panel shrinks rather than run off a small screen.
    private float FitScale() => Math.Min(_dpiScale, Math.Min(_work.Height / _height, _work.Width / PanelWidth));

    /// Opens the window with its right edge at `anchorRight` and centred on `anchorCenterY` (device pixels), kept inside `work`; or
    /// closes it if it is open.
    public void Toggle(int anchorRight, int anchorCenterY, PixelRect work, double scaling)
    {
        if (IsOpen) { Hide(); return; }
        _dpiScale = (float)(scaling > 0 ? scaling : 1);
        _picker = null; _preview.Hot = _preview.Grab = null; _work = work; (_controls, _height) = Layout();
        _scale = FitScale();
        var w = (int)Math.Ceiling(PanelWidth * _scale); var h = (int)Math.Ceiling(_height * _scale);
        var x = Math.Clamp(anchorRight - w, work.X, Math.Max(work.X, work.Right - w));
        var y = Math.Clamp(anchorCenterY - h / 2, work.Y, Math.Max(work.Y, work.Bottom - h));
        _activated = false; _hover = null; _drag = null;
        Place(new PixelRect(x, y, w, h));
        Paint();
        Show();
        Activate();
        _tidy.Start();
    }

    public new void Hide()
    {
        if (!IsVisible) return;
        _drag = null; _preview.Grab = null;
        base.Hide();
        _tidy.Stop();
        _frame?.Dispose(); _frame = null;
        _picture.Bitmap = null; _bitmap?.Dispose(); _bitmap = null;
        SkiaPanelPainter.Release(); _paintedAt = 0;
        _changed("saved");
    }

    public void Destroy() { _closing = true; Hide(); Close(); }

    private void Place(PixelRect rect)
    {
        Width = rect.Width / _dpiScale; Height = rect.Height / _dpiScale;
        Position = rect.Position;
    }

    /// The pointer in the panel's design units.
    private (float X, float Y) Units(PointerEventArgs e)
    {
        var p = e.GetPosition(_picture);
        return ((float)(p.X * _dpiScale / _scale), (float)(p.Y * _dpiScale / _scale));
    }

    private (string Kind, string Id)? PreviewHit(float x, float y) => ProviderView.HitAt(_preview.Hits, _preview.Bar, Docked, x, y, badges: _model.Place);

    private void OnMove(PointerEventArgs e)
    {
        var (x, y) = Units(e);
        if (_drag is not null) { SetSlider(_drag, x); return; }
        if (_preview.Grab is { } grab)
        {
            if (Math.Abs(x - _grabAt.X) + Math.Abs(y - _grabAt.Y) > 4) _grabMoved = true;
            if (_grabMoved) DragInPreview(grab, x, y);
            return;
        }
        var c = PanelLayout.HitControl(_controls, x, y);
        var id = c is not null && SkiaPanelPainter.PaintsHover(c.Kind) ? c.Id : null;
        var hot = c?.Kind == ControlKind.Preview ? PreviewHit(x, y) : null;
        if (id != _hover || hot != _preview.Hot) { var was = _hover; var box = hot != _preview.Hot ? "preview" : null; _hover = id; _preview.Hot = hot; Redraw(was, id, box); }
    }

    private void ClearHover()
    {
        // Nothing is highlighted when the pointer is outside the window.
        if (_drag is not null || _preview.Grab is not null || (_hover is null && _preview.Hot is null)) return;
        var was = _hover; var hadHot = _preview.Hot is not null; _hover = null; _preview.Hot = null;
        Redraw(was, hadHot ? "preview" : null);
    }

    private void OnDown(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_picture).Properties.IsLeftButtonPressed) return;
        var (x, y) = Units(e);
        if (PanelLayout.HitControl(_controls, x, y) is not { } c) return;
        var id = c.Id;
        switch (c.Kind)
        {
            case ControlKind.Slider: _drag = id; e.Pointer.Capture(_picture); SetSlider(id, x); break;
            case ControlKind.Preview:
                // Take hold of a gauge or its text. The positions are remembered as they are now: the order is decided against where the
                // gauges were when the drag began, so the deciding line does not move under the pointer.
                if (PreviewHit(x, y) is not { } hit) break;
                if (hit.Kind == "remove") { _model.Toggle("prov:" + hit.Id); _preview.Hot = null; _picker = null; _changed("prov:" + hit.Id); Relayout(); break; }
                _grabSize = (int)_model.Number("size"); _grabDepth = ProviderView.DepthAt(c.Bounds, Docked, x, y); _asked = null;
                _preview.Grab = hit; _preview.Hot = hit; _grabHits = _preview.Hits.ToList(); _grabAt = (x, y); _grabMoved = false; e.Pointer.Capture(_picture); Redraw("preview");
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
                if (id == "exit" || !IsVisible) return;      // the app is closing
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
            var size = ProviderView.SizeForDrag(_grabSize, _grabDepth, ProviderView.DepthAt(box, Docked, x, y));
            if (size == (int)_model.Number("size")) return;
            _model.SetNumber("size", size); _changed("size"); Redraw("size", "preview");
        }
        else if (grab.Kind == "bar")
        {
            // To the edge the pointer is nearest. Asked once per edge: the bar may refuse it (an edge taken by a panel or dock).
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

    private void CancelGesture()
    {
        if (_drag is null && _preview.Grab is null) return;
        _drag = null; _preview.Grab = _preview.Hot = null;
        _changed("saved"); Redraw(); // keep live changes; an interrupted ring press is not a click
    }

    private void OnUp(PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        var grabAtRelease = _preview.Grab;
        var wasSlider = _drag is not null;
        _preview.Grab = null; _drag = null;
        e.Pointer.Capture(null); // may synchronously raise PointerCaptureLost
        if (grabAtRelease is { } grab)
        {
            _changed("saved");
            // A click on a ring (pressed and let go without dragging): open that limit's colour choices under its provider.
            if (grab.Kind == "ring" && !_grabMoved && _grabHits.FirstOrDefault(h => h.Id == grab.Id) is { } hit && _model.RingKeys(grab.Id) is { Count: > 0 } keys)
            {
                var pick = $"color:{grab.Id}:{keys[ProviderView.RingIndexAt(hit, _grabAt.X, _grabAt.Y, keys.Count)]}";
                _picker = _picker == pick ? null : pick; Relayout(); return;
            }
            Redraw("preview"); return;
        }
        if (wasSlider) { _changed("saved"); Redraw(); }
    }

    private void SetSlider(string id, float x)
    {
        var c = _controls.First(k => k.Id == id);
        var value = PanelLayout.SliderValue(c, x);
        if (value == _model.Number(id)) return;
        _model.SetNumber(id, value); _changed(id);
        if (id == "opacity") Redraw(id); else Redraw(id, "preview");      // the preview draws the body solid, so opacity does not change it
    }

    /// After new readings the list of providers and limits may have changed: lay the panel out again and redraw.
    public void RefreshReadings() { if (IsOpen) Relayout(); }

    private void Relayout()
    {
        if (!IsVisible) return;
        (_controls, _height) = Layout();
        _scale = FitScale();
        var h = (int)Math.Ceiling(_height * _scale); var w = (int)Math.Ceiling(PanelWidth * _scale);
        var x = Math.Max(_work.X, Math.Min(Position.X, _work.Right - w)); var y = Math.Max(_work.Y, Math.Min(Position.Y, _work.Bottom - h));
        Place(new PixelRect(x, y, w, h));
        Paint();
    }

    /// Draws again. With ids, only those controls changed (a highlight moved, a slider's value): each is painted again on its own, as on
    /// Windows. Without ids, everything.
    private void Redraw(params string?[] changed)
    {
        if (!IsVisible) return;
        if (changed.Length == 0) { Paint(); return; }
        var parts = _controls.Where(c => Array.IndexOf(changed, c.Id) >= 0).Select(c => c.Bounds).ToList();
        if (parts.Count > 0) Paint(parts);
    }

    private void Paint(IReadOnlyList<Area>? parts = null)
    {
        // _scale and _dpiScale describe screen geometry, not the backing store (Retina uses points).
        var paintScale = (float)(_scale / _dpiScale * RenderScaling);
        var w = (int)Math.Ceiling(Width * RenderScaling); var h = (int)Math.Ceiling(Height * RenderScaling);
        if (_frame is null || _frame.Width != w || _frame.Height != h)
        {
            _frame?.Dispose(); parts = null;
            _frame = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        }
        using (var g = new SKCanvas(_frame))
        {
            if (parts is not null) foreach (var p in parts) SkiaPanelPainter.DrawPart(g, paintScale, _controls, _height, _model, _hover, _drag, w, h, PanelWidth, _preview, p);
            else SkiaPanelPainter.Draw(g, paintScale, _controls, _height, _model, _hover, _drag, w, h, true, PanelWidth, _preview);
        }
        Present(w, h);
        _paintedAt = Environment.TickCount64;
    }

    private unsafe void Present(int w, int h)
    {
        var size = new PixelSize(w, h);
        if (_bitmap is null || _bitmap.PixelSize != size || Math.Abs(_bitmap.Dpi.X - 96 * RenderScaling) > 0.01)
        {
            var old = _bitmap;
            _bitmap = new WriteableBitmap(size, new Vector(96 * RenderScaling, 96 * RenderScaling), PixelFormat.Bgra8888, AlphaFormat.Premul);
            _picture.Bitmap = _bitmap;
            old?.Dispose();
        }
        using (var buffer = _bitmap.Lock())
        {
            var source = (byte*)_frame!.GetPixels(); var stride = _frame.RowBytes;
            for (var y = 0; y < h; y++)
                new ReadOnlySpan<byte>(source + (long)y * stride, w * 4).CopyTo(new Span<byte>((byte*)buffer.Address + (long)y * buffer.RowBytes, w * 4));
        }
        _picture.InvalidateVisual();
    }

    /// Draws the window's bitmap pixel for pixel; it takes the pointer for the whole window.
    private sealed class Picture : Avalonia.Controls.Control
    {
        internal WriteableBitmap? Bitmap;

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
            if (Bitmap is { } b) context.DrawImage(b, new Rect(b.PixelSize.ToSize(1)), new Rect(b.Size));
        }
    }
}
