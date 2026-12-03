using System.Diagnostics;
using Avalonia;
using Avalonia.Threading;
using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;

namespace UsageBar.Desktop;

/// The free drop, as on Windows (BarWindow.cs there): pulled off its edge the bar becomes a glossy drop under the pointer; thrown at a
/// free edge it splashes and becomes the bar on that edge; let go slowly it rests, and a click sends it to the nearest free edge. The
/// physics and the geometry are the shared ones (DropPhysics, DockGeometry, Seams); only the window and the screens are Avalonia's.
/// The window is the drop's own square while it floats, moved each tick (moving is cheap; resizing every frame stutters).
internal sealed partial class BarWindow
{
    private readonly DropPhysics _drop = new();
    private DispatcherTimer? _dropTimer;
    private bool _float, _held, _dropMoved;     // floating as a drop; held by the pointer; moved since it was grabbed (else the press is a click)
    private PixelPoint _pointer;
    private float _splash = -1;                 // 0..1 while the drop splashes into _splashSide, below 0 otherwise
    private Side _splashSide;
    private long _dropTick;
    private Home _on;                           // the monitor the drop is on (set by Fly)
    private (int X, int Y) _dropDrawn = (int.MinValue, 0);      // where a held drop was last drawn
    private static readonly Side[] AllSides = [Side.Left, Side.Right, Side.Top, Side.Bottom];

    private Home HomeAt(int x, int y, bool nearest)
    {
        var screen = Screens.ScreenFromPoint(new PixelPoint(x, y));
        if (screen is null && nearest)
            screen = Screens.All.OrderBy(s => Distance(s.Bounds, x, y)).FirstOrDefault();
        if (screen is null) return default;
        return new(screen.Bounds, screen.WorkingArea, screen.Scaling > 0 ? screen.Scaling : 1, screen.IsPrimary);

        static long Distance(PixelRect r, int x, int y)
        {
            long dx = x < r.X ? r.X - x : x >= r.Right ? x - r.Right + 1 : 0, dy = y < r.Y ? r.Y - y : y >= r.Bottom ? y - r.Bottom + 1 : 0;
            return dx * dx + dy * dy;
        }
    }

    private static Sides BlockedOn(Home h) => DockPlanner.Blocked(Bx(h.Bounds), Bx(h.Work));

    /// Where the flying or held drop is: the monitor under its centre, the walls that hold it, the sides it may dock on there and the
    /// sides that are open (another monitor continues beyond them, level with the drop: that wall moves out to the far side of the
    /// neighbour, so the drop can be carried or thrown across). "This screen" (StayOnScreen) makes every edge of the monitor a wall.
    private (Home On, Box Walls, Sides Free, Sides Open) Fly()
    {
        int x = (int)Math.Round(_drop.X), y = (int)Math.Round(_drop.Y);
        var on = HomeAt(x, y, nearest: true);
        if (on.Scaling == 0) on = HomeScreen();
        var walls = Bx(on.Work); var open = Sides.None;
        if (!_settings.StayOnScreen)
            foreach (var side in AllSides)
            {
                var (px, py) = Seams.Probe(side, x, y, Bx(on.Bounds));
                var next = HomeAt(px, py, nearest: false);
                if (next.Scaling == 0 || next.Bounds == on.Bounds) continue;
                open |= side.Flag(); walls = Seams.Extend(walls, side, Bx(next.Work));
            }
        _on = on;
        return (on, walls, DockPlanner.Free(BlockedOn(on)), open);
    }

    private float DropScale(Home on) => (float)(on.Scaling * _settings.SizeFactor);

    private void RenderDrop(bool crisp = false)
    {
        var on = _on.Scaling == 0 ? HomeScreen() : _on;
        var scale = DropScale(on); var px = SkiaPainter.DropCanvas(scale); _drop.Radius = SkiaPainter.DropRadius(scale);
        var rect = new PixelRect((int)Math.Round(_drop.X) - px / 2, (int)Math.Round(_drop.Y) - px / 2, px, px);
        if (rect != _placed)
        {
            if (rect.Size != _placed.Size) { Width = px / on.Scaling; Height = px / on.Scaling; }
            _placed = rect;
            Position = rect.Position;
        }
        // Physics and placement stay in screen units; only the picture and crop use backing pixels.
        var ratio = RenderScaling / on.Scaling;
        var pixels = PixelSize.FromSize(new Size(px / on.Scaling, px / on.Scaling), RenderScaling);
        if (_frame is null || _frame.Width != pixels.Width || _frame.Height != pixels.Height)
        {
            _frame?.Dispose();
            _frame = new SKBitmap(new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        }
        var state = new SkiaPainter.DropState((float)_drop.Vx, (float)_drop.Vy, _splash, _splashSide, _settings.SlimIdle);
        SkiaPainter.DrawDrop(_frame, (float)(scale * ratio), Rows(DateTimeOffset.Now), _settings.ShowRemaining, LookFor(Side.Right), state, crisp);
        // A splash is cut at its monitor's edge: the half beyond it must not show on a neighbouring screen. A carried or flying drop is not.
        PixelRect? crop = _splash >= 0 ? new PixelRect(
            (int)Math.Ceiling((on.Bounds.X - rect.X) * ratio), (int)Math.Ceiling((on.Bounds.Y - rect.Y) * ratio),
            (int)Math.Floor((on.Bounds.Right - rect.X) * ratio) - (int)Math.Ceiling((on.Bounds.X - rect.X) * ratio),
            (int)Math.Floor((on.Bounds.Bottom - rect.Y) * ratio) - (int)Math.Ceiling((on.Bounds.Y - rect.Y) * ratio)) : null;
        Blit(pixels, default, RenderScaling, crop);
        if (!crisp) { _crispTimer.Stop(); _crispTimer.Start(); _restTimer.Stop(); }
    }

    /// The docked bar is pulled off its edge and becomes a drop under the pointer.
    private void Detach(PixelPoint p)
    {
        _dragging = false; _pressed = false; _float = true; _held = true; _dropMoved = true; _splash = -1;
        _t = 0; _v = 0; _target = 0; _detail = false;
        _hoverTimer.Stop();
        _panel?.Hide();
        _drop.X = p.X; _drop.Y = p.Y; _drop.Vx = _drop.Vy = 0; _pointer = p; _on = HomeScreen();
        // The detaching pointer may already be across a seam; keep This screen anchored to the original home.
        if (_settings.StayOnScreen)
            (_drop.X, _drop.Y) = DropPhysics.ClampInto(_drop.X, _drop.Y, SkiaPainter.DropRadius(DropScale(_on)), Bx(_on.Work));
        StartDropTimer();
        RenderDrop();
        UpdateFullscreen();
    }

    private void GrabDrop(PixelPoint p)
    {
        if (_splash >= 0) return;
        _held = true; _dropMoved = false; _downAt = p; _pointer = p; _dropDrawn = (int.MinValue, 0);
        StartDropTimer();
    }

    private void MoveHeldDrop(PixelPoint p)
    {
        if (!_held) return;
        _pointer = p;
        if (Math.Abs(p.X - _downAt.X) > 5 || Math.Abs(p.Y - _downAt.Y) > 5) _dropMoved = true;
    }

    private void ReleaseDrop()
    {
        if (!_held) return;
        _held = false;
        var (on, _, free, open) = Fly(); var bounds = Bx(on.Work);      // the monitor it is on, its own edges only
        var scale = DropScale(on);
        if (!_dropMoved)
        {
            // A click on the resting drop: it flies to the nearest free edge, fast enough to splash into it. Not towards another
            // monitor (it would fly through), unless that is the only free edge.
            if (DockGeometry.NearestFree((int)_drop.X, (int)_drop.Y, bounds, (free & ~open) != 0 ? free & ~open : free) is { } near)
            {
                var v = DropPhysics.ThrowSpeedFor(DockGeometry.DistanceToEdge(near, (int)_drop.X, (int)_drop.Y, bounds));
                (_drop.Vx, _drop.Vy) = near switch { Side.Left => (-v, 0.0), Side.Right => (v, 0.0), Side.Top => (0.0, -v), _ => (0.0, v) };
            }
        }
        else if (_drop.Touching(bounds, free, 36 * scale) is { } side)
        {
            // Let go right next to a free edge: it merges into it without a throw (the only way onto an edge shared with another monitor).
            var r = _drop.Radius;
            (_drop.X, _drop.Y) = side switch { Side.Left => (bounds.Left + r, _drop.Y), Side.Right => (bounds.Right - r, _drop.Y), Side.Top => (_drop.X, bounds.Top + r), _ => (_drop.X, bounds.Bottom - r) };
            _drop.Vx = _drop.Vy = 0; _splash = 0; _splashSide = side;
        }
        StartDropTimer();      // otherwise it keeps the speed it had: a throw
    }

    private void StartDropTimer()
    {
        _dropTick = _clock.ElapsedTicks;
        _dropTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => Guard("drop", DropTick));
        _dropTimer.Start();
    }

    private void DropTick()
    {
        var now = _clock.ElapsedTicks; var dt = Math.Min(0.05, (now - _dropTick) / (double)Stopwatch.Frequency); _dropTick = now;
        if (_splash >= 0)
        {
            _splash += (float)(dt / 0.45);
            if (_splash >= 1f) { Dock(_splashSide); return; }
        }
        else if (_held)
        {
            _drop.Follow(_pointer.X, _pointer.Y, dt, Fly().Walls);
            // Held still: the picture and its place are what is on the screen already, so nothing is drawn.
            var at = ((int)Math.Round(_drop.X), (int)Math.Round(_drop.Y));
            if (_drop.Speed < 1 && at == _dropDrawn) return;
            _dropDrawn = at;
        }
        else
        {
            // The walls are the work area, so a panel or dock is never covered; only free sides can be splashed into, and never a side
            // that opens onto another monitor.
            var (_, walls, free, open) = Fly();
            switch (_drop.Step(dt, walls, free & ~open))
            {
                case DropEvent.Splash: _splash = 0; _splashSide = _drop.HitSide; break;
                case DropEvent.Rest: _dropTimer?.Stop(); break;
            }
        }
        RenderDrop();
    }

    /// The splash is over: the drop becomes the bar on that edge, at the place it hit, and swells out once before settling.
    private void Dock(Side side)
    {
        _dropTimer?.Stop();
        _float = false; _held = false; _splash = -1;
        // The monitor it splashed on becomes the bar's own: saved first, then read back, so everything below is about that monitor.
        var on = Fly().On;
        (_settings.ScreenX, _settings.ScreenY) = on.Primary ? (null, null) : ((int?, int?))Seams.Centre(Bx(on.Bounds));
        var home = HomeScreen();
        if ((BlockedOn(home) & side.Flag()) == 0)   // a panel may have moved there in the meantime: then the assigned side is left alone
        {
            _settings.Side = side;
            var full = SkiaPainter.Canvas(MetricsFor(home), 1f, LookFor(side)).Full;
            _settings.TopFraction = DockGeometry.AlongFor(side, (int)Math.Round(side.IsVertical() ? _drop.Y : _drop.X), Bx(home.Work), full);
            Save();
        }
        _placed = default;
        _t = 0; _v = 4f; _target = 0; Kick();
        ApplyAlwaysOpen();
        Render(); UpdateFullscreen();
    }

    /// Back to the docked bar without choosing a new side (Reset position, Lock to side).
    private void StopFloating()
    {
        if (!_float) return;
        _dropTimer?.Stop();
        _float = false; _held = false; _splash = -1; _t = 0; _v = 4f; _target = 0; _placed = default; Kick();
        ApplyAlwaysOpen(); UpdateFullscreen();
    }

    /// A resting drop must stay reachable: after a screen change it is moved back inside the work area of the nearest monitor.
    private void KeepDropOnScreen()
    {
        if (!_float || _held || _splash >= 0) return;
        var (x, y) = DropPhysics.ClampInto(_drop.X, _drop.Y, _drop.Radius, Bx(Fly().On.Work));
        if (x == _drop.X && y == _drop.Y) return;
        _drop.X = x; _drop.Y = y; _drop.Vx = _drop.Vy = 0; RenderDrop(crisp: true);
    }
}
