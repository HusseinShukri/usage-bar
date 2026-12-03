using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;

namespace UsageBar.Desktop;

/// The bar: one borderless, see-through, top-most window on a screen edge. At rest it is exactly the closed bar's size; when the
/// pointer arrives it grows once to the open bar's size and the animation runs inside it, and it shrinks back when the bar has
/// closed. (Resizing a window every frame stutters on macOS and X11.) `--window` shows the open bar in an ordinary window instead,
/// for desktops where a see-through docked window does not work.
internal sealed partial class BarWindow : Window
{
    private readonly bool _demo, _plain;
    private readonly IClassicDesktopStyleApplicationLifetime _life;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly HoverTracker _hover = new(TimeSpan.FromMilliseconds(350));
    private readonly Surface _surface = new();
    private readonly DispatcherTimer _hoverTimer, _crispTimer, _restTimer, _houseTimer;
    private BarSettings _settings;
    private DesktopSettings _desktop;

    private float _t, _v, _target;          // spring: expansion 0..1, velocity, goal
    private long _lastTick;
    private bool _frameRequested, _pointerInside, _menuOpen;
    private const float PeekT = 0.4f;
    private bool _detail;                   // slim + click: the details are open (after a click)

    // what is on the screen: the window's place and size in device pixels, and where the bar picture sits inside it
    private PixelRect _placed;
    private SKBitmap? _frame;
    private WriteableBitmap? _bitmap;

    public BarWindow(bool demo, bool plain, IClassicDesktopStyleApplicationLifetime life)
    {
        _demo = demo; _plain = plain; _life = life;
        _settings = BarSettings.Load(AppPaths.SettingsPath).Normalize(); // missing/corrupt files also need the two default providers
        _desktop = DesktopSettings.Load(AppPaths.DesktopPath);
        _usage = _demo ? Demo.Data() : ProviderView.Starting();
        if (_demo) _forecasts = new() { ["claude"] = Format.Forecast(TimeSpan.FromHours(25)) };

        Title = "Usage Bar";
        Content = _surface;
        CanResize = false;
        if (_plain)
        {
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x30));
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else
        {
            WindowDecorations = WindowDecorations.None;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = _settings.KeepOnTop;
            Background = Brushes.Transparent;
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        }
        Icon = AppIcon.Window();

        _hoverTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, (_, _) => Guard("hover", OnHoverTick)) { IsEnabled = false };
        _crispTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => Guard("crisp", OnStill)) { IsEnabled = false };
        _restTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => Guard("rest", OnRest)) { IsEnabled = false };
        _houseTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Guard("housekeeping", Housekeeping)) { IsEnabled = false };

        _surface.PointerEntered += (_, e) => Guard("pointer", () => OnPointerOver(e));
        _surface.PointerMoved += (_, e) => Guard("pointer", () => OnPointerMove(e));
        _surface.PointerExited += (_, _) => _pointerInside = false;
        _surface.PointerPressed += (_, e) => Guard("press", () => OnPress(e));
        _surface.PointerReleased += (_, e) => Guard("release", () => OnRelease(e));
        _surface.PointerCaptureLost += (_, _) => Guard("bar capture", CancelPointerGesture);
        ScalingChanged += (_, _) => Guard("backing scale", () => { if (IsVisible) Render(crisp: true); });
        Closing += (_, e) =>
        {
            if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) { Cleanup(); return; }
            if (!_quitting) { e.Cancel = true; HideBar(); } // an ordinary window-manager close only hides the bar
        };
    }

    /// Runs one UI callback; an error is written to the crash log and the bar carries on.
    private static void Guard(string where, Action action)
    {
        try { action(); }
        catch (Exception e) { Program.Log(where, e); }
    }

    internal void Start()
    {
        Screens.Changed += (_, _) => Guard("screens", () => { _panel?.Hide(); _rows = null; KeepDropOnScreen(); Render(); UpdateFullscreen(); });
        if (!_plain && OperatingSystem.IsWindows() && TryGetPlatformHandle()?.HandleDescriptor == "HWND")
            Win32Properties.AddWndProcHookCallback(this, ObserveShowWindow);
        CreateTray();
        if (_settings.BarVisible || _plain) Show();
        Render(crisp: true);
        ApplyAlwaysOpen();
        _houseTimer.Start();
        UpdateFullscreen();
        // Housekeeping consumes pending activation even if it arrived during startup.
        if (!_demo) { WatchReport(); ScheduleNext(); StartRefresh(manual: false); }
    }

    // ---- geometry --------------------------------------------------------------------------------------------------------

    private readonly record struct Home(PixelRect Bounds, PixelRect Work, double Scaling, bool Primary = true);

    /// The screen the bar lives on: the one at the point saved in the settings, else the main one.
    private Home HomeScreen()
    {
        var screen = _settings.ScreenX is { } x && _settings.ScreenY is { } y ? Screens.ScreenFromPoint(new PixelPoint(x, y)) : null;
        screen ??= Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null) return new(new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1080), 1);
        return new(screen.Bounds, screen.WorkingArea, screen.Scaling > 0 ? screen.Scaling : 1, screen.IsPrimary);
    }

    private static Box Bx(PixelRect r) => new(r.X, r.Y, r.Right, r.Bottom);

    private Side ShownSide(Home home) => _plain ? Side.Right : DockPlanner.Effective(_dragging ? _dragSide : _settings.Side, DockPlanner.Blocked(Bx(home.Bounds), Bx(home.Work)));

    private bool ClickMode => _settings.SlimIdle && _settings.DetailsOnClick;
    private float PeekFor => ClickMode ? PeekT : 1f;
    private float OpenTarget => ClickMode && !_detail && !_settings.AlwaysOpen ? PeekT : 1f;

    private SkiaPainter.Look LookFor(Side side) => new(_settings.OpacityPercent / 100f, _settings.MonoColors, _settings.SlimIdle && !_plain, PeekFor, side,
        _settings.LimitNames, _settings.ShowNumbers, _settings.ColorBlindSafe, _settings.OutlineTint);

    private SkiaPainter.Metrics MetricsFor(Home home) => SkiaPainter.Metrics.For((float)(home.Scaling * _settings.SizeFactor), Rows(_time.GetLocalNow()),
        _settings.LimitNames, _settings.ShowNumbers, _settings.TextPlace, _settings.ShowRemaining, _settings.ColorBlindSafe);

    /// Open while anything is shown beyond the closed bar (moving, or held open); closed once the spring has settled at 0.
    private bool WantsOpenSize => _plain || _target > 0 || _t > 0.001f || Math.Abs(_v) > 0.02f;

    /// Where the window goes and how big it is, in device pixels.
    private PixelRect WindowRect(Home home, SkiaPainter.Metrics m, SkiaPainter.Look look)
    {
        var (w, h, full) = SkiaPainter.Canvas(m, WantsOpenSize ? 1.15f : 0f, look);   // 1.15: room for the spring's overshoot
        if (_plain) return new PixelRect(Position, new PixelSize(w, h));
        var side = look.Side;
        var place = DockGeometry.Place(side, _settings.TopFraction, Bx(home.Bounds), Bx(home.Work), side.IsVertical() ? w : h, side.IsVertical() ? h : w, full);
        return new PixelRect(place.Left, place.Top, place.Right - place.Left, place.Bottom - place.Top);
    }

    /// Where the bar picture of the current frame sits in the window (as the Windows recorder composes frames).
    private static PixelPoint Offset(Side side, PixelSize window, int w, int h) => new(
        side switch { Side.Right => window.Width - w, Side.Left => 0, _ => (window.Width - w) / 2 },
        side switch { Side.Bottom => window.Height - h, Side.Top => 0, _ => (window.Height - h) / 2 });

    // ---- drawing ---------------------------------------------------------------------------------------------------------

    private void Render(bool crisp = false)
    {
        if (_float) { RenderDrop(crisp); return; }
        var home = HomeScreen();
        var side = ShownSide(home); var look = LookFor(side); var m = MetricsFor(home);
        var rect = WindowRect(home, m, look);
        if (rect != _placed)
        {
            if (rect.Size != _placed.Size) { Width = rect.Width / home.Scaling; Height = rect.Height / home.Scaling; }
            _placed = rect;
            if (!_plain) Position = rect.Position;
        }
        var t = _plain ? 1f : _t;
        // Placement and hit tests use screen coordinates; the raster uses the window backing scale.
        var pixels = PixelSize.FromSize(new Size(rect.Width / home.Scaling, rect.Height / home.Scaling), RenderScaling);
        var paint = SkiaPainter.Metrics.For((float)(RenderScaling * _settings.SizeFactor), Rows(_time.GetLocalNow()),
            _settings.LimitNames, _settings.ShowNumbers, _settings.TextPlace, _settings.ShowRemaining, _settings.ColorBlindSafe);
        var (w, h, _) = SkiaPainter.Canvas(paint, t, look);
        if (_frame is null || _frame.Width != w || _frame.Height != h)
        {
            _frame?.Dispose();
            _frame = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        }
        var now = _time.GetLocalNow();
        var rows = Rows(now);
        SkiaPainter.Draw(_frame, paint, t, _plain ? 0f : _v, rows, _settings.ShowRemaining, now, _forecasts, look, crisp);
        Blit(pixels, Offset(side, pixels, w, h), RenderScaling);
        RememberCountdown(rows, now);
        if (!crisp) { _crispTimer.Stop(); _crispTimer.Start(); _restTimer.Stop(); }
    }

    /// Copies the frame into the window's bitmap at its place; everything around it is transparent. With `crop` (in the window's own
    /// pixels) only the part inside it is shown.
    private unsafe void Blit(PixelSize size, PixelPoint at, double scaling, PixelRect? crop = null)
    {
        if (_bitmap is null || _bitmap.PixelSize != size || Math.Abs(_bitmap.Dpi.X - 96 * scaling) > 0.01)
        {
            var old = _bitmap;
            _bitmap = new WriteableBitmap(size, new Vector(96 * scaling, 96 * scaling), PixelFormat.Bgra8888, AlphaFormat.Premul);
            _surface.Picture = _bitmap;
            old?.Dispose();
        }
        var frame = _frame!;
        using (var buffer = _bitmap.Lock())
        {
            var rows = size.Height; var rowBytes = buffer.RowBytes;
            for (var y = 0; y < rows; y++) new Span<byte>((byte*)buffer.Address + (long)y * rowBytes, size.Width * 4).Clear();
            int x0 = Math.Max(0, at.X), y0 = Math.Max(0, at.Y);
            int x1 = Math.Min(size.Width, at.X + frame.Width), y1 = Math.Min(size.Height, at.Y + frame.Height);
            if (crop is { } c) { x0 = Math.Max(x0, c.X); y0 = Math.Max(y0, c.Y); x1 = Math.Min(x1, c.Right); y1 = Math.Min(y1, c.Bottom); }
            if (x1 > x0 && y1 > y0)
            {
                var source = (byte*)frame.GetPixels(); var stride = frame.RowBytes;
                for (var y = y0; y < y1; y++)
                    new ReadOnlySpan<byte>(source + (long)(y - at.Y) * stride + (x0 - at.X) * 4, (x1 - x0) * 4)
                        .CopyTo(new Span<byte>((byte*)buffer.Address + (long)y * rowBytes + x0 * 4, (x1 - x0) * 4));
            }
        }
        _surface.InvalidateVisual();
    }

    /// Fast frames while anything moves; once still for a moment, one 3x supersampled frame for smooth text.
    private void OnStill()
    {
        _crispTimer.Stop();
        if (_float ? _held || _splash >= 0 || _drop.Speed > 0 : _dragging || Math.Abs(_target - _t) > 0.002f || Math.Abs(_v) > 0.02f) { _crispTimer.Start(); return; }
        Render(crisp: true);
        GC.Collect();
        _restTimer.Stop(); _restTimer.Start();
    }

    /// Still for a few seconds: hand back what the animation used. The picture on the screen stays in the window's bitmap.
    private void OnRest()
    {
        _restTimer.Stop();
        _frame?.Dispose(); _frame = null;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    // ---- spring animation: frames are requested only while something moves --------------------------------------------------

    private void SetTarget(float target)
    {
        if (_target == target) return;
        _target = target;
        Kick();
    }

    private void Kick()
    {
        _lastTick = _clock.ElapsedTicks;
        if (_frameRequested) return;
        _frameRequested = true;
        RequestAnimationFrame(_ => { _frameRequested = false; Guard("frame", Step); });
    }

    private void Step()
    {
        if (_float) return;
        var now = _clock.ElapsedTicks;
        var dt = Math.Min(0.05f, (now - _lastTick) / (float)Stopwatch.Frequency); _lastTick = now;
        var opening = _target > _t;   // growing: soft and a little bouncy; shrinking: calm. The same springs as on Windows.
        float stiffness = opening ? 50f : _settings.SlimIdle ? 24f : 38f, damping = opening ? 7.5f : _settings.SlimIdle ? 9.6f : 10.5f;
        if (_settings.MotionSpeed == 1) { stiffness = 120f; damping = opening ? 14f : 19.5f; }
        if (_settings.MotionSpeed == 2) { _t = _target; _v = 0; }
        else if (_settings.MotionSpeed == 1)
            for (var left = dt; left > 1e-5f;) { var h = Math.Min(left, 0.005f); left -= h; _v += (stiffness * (_target - _t) - damping * _v) * h; _t += _v * h; }
        else { _v += (stiffness * (_target - _t) - damping * _v) * dt; _t += _v * dt; }
        var settled = Math.Abs(_target - _t) < 0.002f && Math.Abs(_v) < 0.02f;
        if (settled) { _t = _target; _v = 0; }
        Render();
        if (!settled) Kick();
    }

    // ---- pointer ---------------------------------------------------------------------------------------------------------

    private bool _pressed, _dragging, _quitting;
    private PixelPoint _downAt;
    private Side _dragSide;
    private int _dragStartAlong;
    private double _dragStartFraction;
    private SkiaPainter.BarAction _actionDown;

    /// The pointer in the bar picture's own pixels (the coordinates the painter's hit tests use).
    private (SkiaPainter.BarAction Action, int X, int Y) Hit(PointerEventArgs e)
    {
        if (_float) return (SkiaPainter.BarAction.None, 0, 0);
        var home = HomeScreen(); var look = LookFor(ShownSide(home)); var m = MetricsFor(home);
        var t = _plain ? 1f : _t;
        var (w, h, _) = SkiaPainter.Canvas(m, t, look);
        var at = Offset(look.Side, _placed.Size, w, h);
        var p = e.GetPosition(_surface);
        var x = (int)Math.Round(p.X * home.Scaling) - at.X; var y = (int)Math.Round(p.Y * home.Scaling) - at.Y;
        return (t < 0.6f ? SkiaPainter.BarAction.None : SkiaPainter.ActionAt(m, t, look, w, h, x, y), x, y);
    }

    private PixelPoint ScreenPoint(PointerEventArgs e) => _surface.PointToScreen(e.GetPosition(_surface));

    private void OnPointerOver(PointerEventArgs e)
    {
        if (_plain || _dragging || _float) return;
        _pointerInside = true;
        _hover.Update(true, DateTimeOffset.Now);
        SetTarget(OpenTarget);
        _hoverTimer.Start();
    }

    private void OnPointerMove(PointerEventArgs e)
    {
        if (_float) { MoveHeldDrop(ScreenPoint(e)); return; }
        if (_dragging) { DragTo(ScreenPoint(e)); return; }
        OnPointerOver(e);
    }

    private void OnHoverTick()
    {
        if (_float) { _hoverTimer.Stop(); return; }
        var inside = _dragging || _settings.AlwaysOpen || _menuOpen || _panel?.IsOpen == true || _pointerInside || _surface.IsPointerOver;
        if (_hover.Update(inside, DateTimeOffset.Now)) return;
        _hoverTimer.Stop(); _detail = false; SetTarget(0);
    }

    private void OnPress(PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(_surface);
        if (point.Properties.IsRightButtonPressed) { OpenMenu(); e.Handled = true; return; }
        if (!point.Properties.IsLeftButtonPressed) return;
        if (_float) { e.Pointer.Capture(_surface); GrabDrop(ScreenPoint(e)); return; }
        var hit = Hit(e);
        if (e.ClickCount == 2 && hit.Action == SkiaPainter.BarAction.None) { StartRefresh(manual: true); return; }
        _actionDown = hit.Action;
        e.Pointer.Capture(_surface);
        if (_actionDown != SkiaPainter.BarAction.None) return;
        _downAt = ScreenPoint(e); _pressed = true;
        BeginDrag(_downAt);
    }

    private void OnRelease(PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        try
        {
            // Read the completed gesture before dropping capture: Avalonia notifies capture loss synchronously.
            if (_float) { ReleaseDrop(); return; }
            var action = _actionDown; _actionDown = SkiaPainter.BarAction.None;
            if (action != SkiaPainter.BarAction.None)
            {
                if (action == Hit(e).Action)
                {
                    if (action == SkiaPainter.BarAction.Refresh) StartRefresh(manual: true);
                    else OpenPanel(fromTray: false);
                }
                return;
            }
            EndDrag();
            if (!_pressed) return;
            _pressed = false;
            var up = ScreenPoint(e);
            if (ClickMode && _t > 0.2f && Math.Abs(up.X - _downAt.X) < 5 && Math.Abs(up.Y - _downAt.Y) < 5) { _detail = !_detail; SetTarget(OpenTarget); }
        }
        finally { if (ReferenceEquals(e.Pointer.Captured, _surface)) e.Pointer.Capture(null); }
    }

    private void CancelPointerGesture()
    {
        _actionDown = SkiaPainter.BarAction.None; _pressed = false;
        if (_dragging) EndDrag();
        if (!_held) return;
        // Losing capture isn't a release or a throw. Leave the drop resting and reachable where it is.
        _held = false; _drop.Vx = _drop.Vy = 0; _dropTimer?.Stop(); RenderDrop(crisp: true);
    }

    // ---- drag to slide along the edge; pulled clearly outward it comes off as a drop (BarWindow.Drop.cs) ------------------------

    private void BeginDrag(PixelPoint p)
    {
        if (_plain || _settings.LockPosition) return;
        _dragSide = ShownSide(HomeScreen()); // capture the displayed edge before ShownSide starts using the drag edge
        _dragging = true;
        _dragStartAlong = _dragSide.IsVertical() ? p.Y : p.X; _dragStartFraction = _settings.TopFraction;
    }

    private void DragTo(PixelPoint p)
    {
        var home = HomeScreen();
        var m = MetricsFor(home);
        // Pulled away from the edge (clearly outward, not just a wobble while sliding along it): the bar comes off as a drop.
        if (!_settings.LockSide)
        {
            var away = _dragSide switch { Side.Right => _downAt.X - p.X, Side.Left => p.X - _downAt.X, Side.Top => p.Y - _downAt.Y, _ => _downAt.Y - p.Y };
            var sideways = Math.Abs(_dragSide.IsVertical() ? p.Y - _downAt.Y : p.X - _downAt.X);
            if (away > 64 * m.Scale && away > sideways * 0.5) { Detach(p); return; }
        }
        var full = SkiaPainter.Canvas(m, 1f, LookFor(_dragSide)).Full;
        var along = _dragSide.IsVertical() ? p.Y : p.X;
        var span = (_dragSide.IsVertical() ? home.Work.Height : home.Work.Width) - full;
        if (span <= 0) return;
        var fraction = Math.Clamp(_dragStartFraction + (along - _dragStartAlong) / (double)span, 0, 1);
        if (Math.Abs(fraction - _settings.TopFraction) < 1e-6) return;
        _settings.TopFraction = fraction;
        Render();
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        Save();
        Render();
    }

    // ---- visibility ------------------------------------------------------------------------------------------------------

    private void ApplyAlwaysOpen()
    {
        if (_plain) return; // drawn open without storing a different docked preference
        if (_settings.AlwaysOpen || _panel?.IsOpen == true) { _hover.Update(true, DateTimeOffset.Now); SetTarget(OpenTarget); }
        _hoverTimer.Start();   // the tick opens or closes the bar to match
    }

    private bool _backendHidden;

    // The Win32 backend can receive a shell hide without updating Avalonia IsVisible. Observe only our own window.
    private nint ObserveShowWindow(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0018 /* WM_SHOWWINDOW */) _backendHidden = wParam == 0;
        return 0;
    }

    private void RecoverEdgeVisibility()
    {
        if (_plain || _closed || _quitting || !_settings.BarVisible || _fullscreenHidden || WindowState == WindowState.Minimized) return;
        if (_backendHidden && IsVisible) Hide(); // synchronize the managed flag before Show
        if (!IsVisible) Show();  // the edge window has ShowActivated=false
    }

    private void HideBar() { _settings.BarVisible = false; Save(); Hide(); UpdateFullscreen(); UpdateTray(); }

    private void ShowBar() { _settings.BarVisible = true; Save(); if (!_fullscreenHidden) { Show(); Render(crisp: true); } UpdateFullscreen(); UpdateTray(); }

    /// Starting the app again while it runs: show the bar, put it back in the middle of its edge (in case it was dragged or
    /// placed where it cannot be seen) and open it once.
    private void ShowFromSecondStart()
    {
        if (_closed || _quitting) return;
        if (!_plain) { StopFloating(); _settings.TopFraction = 0.5; _placed = default; }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        // A desktop manager may have unmapped a logically visible window. Remap only on an explicit reopen.
        if (IsVisible && !_fullscreenHidden) Hide();
        ShowBar();
        if (_plain) return;
        _hover.Update(true, DateTimeOffset.Now);
        SetTarget(OpenTarget);
        _hoverTimer.Start();
    }

    private void Quit()
    {
        if (_quitting) return;
        Cleanup();
        _life.Shutdown();
    }

    // Also used by framework/OS shutdown: never recursively request lifetime shutdown from Closing.
    private void Cleanup()
    {
        if (_quitting) return;
        _quitting = true;
        _fullscreenMonitor?.Dispose();
        _dropTimer?.Stop();
        _houseTimer.Stop(); _hoverTimer.Stop(); _crispTimer.Stop(); _restTimer.Stop();
        _panel?.Destroy();
        Save();
        CloseFeeds();
        _tray?.Dispose();
    }

    private void Save() => _settings.Save(AppPaths.SettingsPath);

    /// Draws the window's bitmap, pixel for pixel. Not hit-testable itself: the window gets the pointer.
    private sealed class Surface : Avalonia.Controls.Control
    {
        internal WriteableBitmap? Picture;

        public Surface() => Background = Brushes.Transparent;

        public IBrush? Background { get; set; }

        public override void Render(DrawingContext context)
        {
            if (Background is not null) context.FillRectangle(Background, new Rect(Bounds.Size));
            if (Picture is { } picture) context.DrawImage(picture, new Rect(picture.PixelSize.ToSize(1)), new Rect(picture.Size));
        }
    }
}
