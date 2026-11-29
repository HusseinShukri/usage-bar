using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using UsageBar.Core;

namespace UsageBar;

/// The side bar: one transparent, non-activating, top-most window docked to an edge of a monitor (the right edge of the main one at first),
/// plus a tray icon (two rings) so usage stays visible when the bar is hidden.
internal sealed class BarWindow
{
    private const nuint TimerRefresh = 1, TimerSpring = 2, TimerHouse = 3, TimerHover = 4, TimerCreds = 5, TimerAlive = 6, TimerCrisp = 7, TimerTrim = 9;
    private const uint MsgFetched = Native.WM_APP + 1, MsgTray = Native.WM_APP + 2, MsgCreds = Native.WM_APP + 3, MsgReshow = Native.WM_APP + 4;
    private const string ClassName = "UsageBarWindow";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// USAGEBAR_DIR redirects settings and cache: test copies must never touch the real ones.
    internal static readonly string Dir = Environment.GetEnvironmentVariable("USAGEBAR_DIR") is { Length: > 0 } custom
        ? custom : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageBar");
    private static readonly string SettingsPath = Path.Combine(Dir, "settings.json"), CachePath = Path.Combine(Dir, "cache.json"), HistoryPath = Path.Combine(Dir, "history.json");

    private readonly bool _demo;
    private readonly WndProc _proc;
    private readonly UsageService _service = UsageService.CreateDefault();
    private readonly object _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<FileSystemWatcher> _watchers = [];
    private UsageHistory _history = new();
    private BarSettings _settings = new();
    private IReadOnlyList<ProviderUsage> _usage = [];
    private IReadOnlyList<ProviderUsage>? _pending;
    private Dictionary<string, string> _forecasts = [];
    private nint _hwnd, _trayIcon;
    private uint _taskbarCreated;
    private SettingsPanel _panel = null!;   // the settings window
    private SettingsModel _model = null!;
    private DateTimeOffset _updateAsked;    // when a newer release was last looked for
    private string? _updateFound;
    private readonly HoverTracker _hover = new(TimeSpan.FromMilliseconds(350));
    private bool _refreshing, _dragging, _fullscreenHidden;
    private float _t, _v, _target;          // spring: expansion 0..1, velocity, goal
    private long _lastTick;
    private int _dragStartY; private double _dragStartFraction;

    public BarWindow(bool demo) { _demo = demo; _proc = WindowProc; }

    public void Run()
    {
        _settings = BarSettings.Load(SettingsPath);
        UpdateBlocked();
        _history = UsageHistory.Load(HistoryPath);
        var model = _model = new SettingsModel(_settings, IsAutostart, SetAutostart, () => _usage);
        if (Environment.GetEnvironmentVariable("USAGEBAR_DIR") is { Length: > 0 }) { _updateAsked = DateTimeOffset.MaxValue; model.Update = Environment.GetEnvironmentVariable("USAGEBAR_UPDATE"); }   // a test copy never asks GitHub
        _panel = new SettingsPanel(model, ApplySetting, (Graphics g, Area box, float scale, out Area bar) => PaintPreview(g, box, scale, Rows(DateTimeOffset.Now), _settings, ShownSide, out bar), () => ShownSide);
        _usage = _demo ? DemoData() : ProviderView.Starting(UsageCache.Load(CachePath));
        if (_demo) _forecasts = new() { ["claude"] = Format.Forecast(TimeSpan.FromHours(25)) }; else RebuildForecasts();

        var wc = new WNDCLASSEXW
        {
            Size = (uint)Marshal.SizeOf<WNDCLASSEXW>(), Style = 0x8 /* CS_DBLCLKS */, WndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            Instance = Native.GetModuleHandleW(null), Cursor = Native.LoadCursorW(0, 32512), ClassName = ClassName,
        };
        Native.RegisterClassExW(ref wc);
        _hwnd = Native.CreateWindowExW((uint)(Native.WS_EX_LAYERED | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE),
            ClassName, "Usage Bar", 0x80000000 /* WS_POPUP */, 0, 0, 0, 0, 0, 0, wc.Instance, 0);
        _taskbarCreated = Native.RegisterWindowMessageW("TaskbarCreated");

        Render();
        ApplyVisibility();
        ApplyTopmost();
        if (_settings.AlwaysOpen) ApplyAlwaysOpen();
        TrayUpdate(add: true);
        Native.SetTimer(_hwnd, TimerHouse, 2000, 0);
        Native.SetTimer(_hwnd, TimerAlive, 1000, 0);   // safety net: the bar must never stay hidden by accident
        if (!_demo) { WatchLogins(); ScheduleNext(null); StartRefresh(); }

        while (Native.GetMessageW(out var msg, 0, 0, 0) > 0) { Native.TranslateMessage(ref msg); Native.DispatchMessageW(ref msg); }
        foreach (var watcher in _watchers) watcher.Dispose();
        TrayRemove();
    }

    internal static IReadOnlyList<ProviderUsage> DemoData(string variant = "ok")
    {
        var now = DateTimeOffset.Now;
        var claude = new ProviderUsage("claude", "Claude", [new UsageWindow("5h", 27, now.AddHours(2.2)), new UsageWindow("Week", 48, now.AddHours(40))], ProviderStatus.Ok, now.AddMinutes(-25));
        var codex = new ProviderUsage("codex", "Codex", [new UsageWindow("Week", 79, now.AddHours(100))], ProviderStatus.Ok, now);
        return variant switch
        {
            "rate" => [ProviderUsage.Merge(claude, ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "Rate limited")), codex],
            "expired" => [ProviderUsage.Merge(claude, ProviderUsage.Empty("claude", "Claude", ProviderStatus.TokenExpired, "Token expired")), ProviderUsage.Empty("codex", "Codex", ProviderStatus.TokenExpired, "Token expired")],
            "low" => [claude with { Windows = [new UsageWindow("5h", 93, now.AddMinutes(48)), new UsageWindow("Week", 48, now.AddHours(40))] }, codex],
            // more limits per provider, and one provider alone (for layout checks)
            "limits" => [claude with { FetchedAt = now, Windows = [.. claude.Windows, new UsageWindow("Fable", 91, now.AddHours(40), false, "weekly:fable")] }, codex with { Windows = [new UsageWindow("5h", 40, now.AddHours(3)), .. codex.Windows] }],
            "worst" => [claude with { FetchedAt = now, Windows = [new UsageWindow("5h", 0, now.AddHours(2), true), new UsageWindow("Review", 0, now.AddHours(40), true, "review:weekly"), new UsageWindow("Sonnet", 100, now.AddHours(40), false, "weekly:sonnet")] }, codex],
            "lowlimits" => [claude with { FetchedAt = now, Windows = [new UsageWindow("5h", 93, now.AddMinutes(48)), new UsageWindow("Week", 48, now.AddHours(40)), new UsageWindow("Fable", 30, now.AddHours(40), false, "weekly:fable")] }, codex with { Windows = [new UsageWindow("Week", 96, now.AddHours(100))] }],
            "three1" => [claude with { FetchedAt = now, Windows = [.. claude.Windows, new UsageWindow("Fable", 31, now.AddHours(40), false, "weekly:fable")] }, codex],
            "solo" => [claude with { FetchedAt = now }],

            // a first run, nothing saved: before the first answer, with both logins expired, and with Claude refusing the first request
            "starting" => [.. ProviderView.Starting([])],
            "firstexpired" => [ProviderUsage.Empty("claude", "Claude", ProviderStatus.TokenExpired, "Token expired"), ProviderUsage.Empty("codex", "Codex", ProviderStatus.TokenExpired, "Token expired")],
            "firstlimited" => [ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "Rate limited"), codex],
            // the 5-hour limit has just reset: nothing used, and no countdown until it is used again
            "fresh" => [claude with { FetchedAt = now, Windows = [new UsageWindow("5h", 0, null), new UsageWindow("Week", 76, now.AddHours(69)), new UsageWindow("Fable", 29, now.AddHours(69), false, "weekly:fable")] }, codex],
            "nologin" => [ProviderUsage.Empty("claude", "Claude", ProviderStatus.NotInstalled), ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)],
            "onelogin" => [claude with { FetchedAt = now }, ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)],
            "solo3" => [claude with { FetchedAt = now, Windows = [.. claude.Windows, new UsageWindow("Fable", 91, now.AddHours(40), false, "weekly:fable")] }],
            _ => [claude with { FetchedAt = now }, codex],
        };
    }

    /// The text place for looks checks: USAGEBAR_PLACE=Below|Right|Above|Left, or the older USAGEBAR_BESIDE=1 (to the right, strips only).
    private static TextPlace EnvPlace(Side side) =>
        Enum.TryParse<TextPlace>(Environment.GetEnvironmentVariable("USAGEBAR_PLACE"), true, out var place) ? place
        : !side.IsVertical() && Environment.GetEnvironmentVariable("USAGEBAR_BESIDE") == "1" ? TextPlace.Right : TextPlace.Below;


    /// Render the README throw animation with the live physics and painters. Writes 60 PNG frames per second
    /// and a pointer track (`<prefix>-pointer.txt`) for the recording.
    internal static void RecordThrow(string prefix, float scale)
    {
        const int stageW = 640, stageH = 420;
        var usage = Rows(DemoData("limits")); var forecasts = new Dictionary<string, string>();
        var bounds = new Box(0, 0, stageW, stageH); const Sides free = Sides.Left | Sides.Top | Sides.Right;      // the taskbar is at the bottom
        var drop = new DropPhysics { Radius = Painter.DropRadius(scale) };
        var px = Painter.DropCanvas(scale); var frame = 0; const double dt = 1 / 60.0; var pointer = new List<string>();
        void Save(Action<Graphics> paint, double mx, double my, bool held)
        {
            using var full = new Bitmap(stageW, stageH, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(full)) paint(g);
            full.Save($"{prefix}-{frame++:0000}.png", ImageFormat.Png);
            pointer.Add(FormattableString.Invariant($"{mx:0} {my:0} {(held ? 1 : 0)}"));
        }
        void Bar(Graphics g, Side side, float t, float v, double along)
        {
            var look = new Painter.Look(1f, false, false, 1f, side, Outline: SnapOutline()); var m = Painter.Metrics.For(scale, usage);
            var (w, h, _) = Painter.Canvas(m, t, look);
            using var part = new RawBitmap(w, h);
            using (var pg = Graphics.FromImage(part.Bitmap)) Painter.Draw(pg, part.Bits, w, h, m, t, v, usage, true, DateTimeOffset.Now, forecasts, look, crisp: v == 0);
            int x = side switch { Side.Right => stageW - w, Side.Left => 0, _ => (int)Math.Clamp(along - w / 2.0, 0, stageW - w) };
            int y = side switch { Side.Bottom => stageH - h, Side.Top => 0, _ => (int)Math.Clamp(along - h / 2.0, 0, stageH - h) };
            g.DrawImageUnscaled(part.Bitmap, x, y);
        }
        void Drop(Graphics g, float splash, Side wall)
        {
            using var part = new RawBitmap(px, px);
            using (var pg = Graphics.FromImage(part.Bitmap)) Painter.DrawDrop(pg, part.Bits, px, scale, usage, true, Painter.Look.Default with { Outline = SnapOutline() }, new((float)drop.Vx, (float)drop.Vy, splash, wall, false), crisp: drop.Speed == 0 && splash < 0);
            g.DrawImageUnscaled(part.Bitmap, (int)Math.Round(drop.X) - px / 2, (int)Math.Round(drop.Y) - px / 2);
        }
        double mx = stageW - 40 * scale, my = stageH / 2.0;
        // 1. at rest on the right edge; the pointer comes to it
        for (var i = 0; i < 40; i++) { var k = i / 39.0; Save(g => Bar(g, Side.Right, 0, 0, stageH / 2.0), stageW * 0.62 + (mx - stageW * 0.62) * k, stageH * 0.7 + (my - stageH * 0.7) * k, false); }
        // 2. pulled off: a drop that follows the pointer in a loop, a little behind it
        drop.X = mx; drop.Y = my;
        for (var i = 0; i < 80; i++)
        {
            var k = i / 79.0; var a = k * Math.PI * 1.5;
            mx = stageW * 0.52 + stageW * 0.30 * Math.Cos(a) * (1 - 0.35 * k); my = stageH * 0.45 - stageH * 0.22 * Math.Sin(a);
            drop.Follow(mx, my, dt, bounds); Save(g => Drop(g, -1, Side.Left), mx, my, true);
        }
        // 3. thrown down at the taskbar edge: it bounces (nothing docks there) and comes to rest
        drop.Vx = -1000 * scale; drop.Vy = 800 * scale;
        for (var i = 0; i < 150; i++)
        {
            drop.Step(dt, bounds, free);
            if (drop.Speed < 70) { drop.Vx = drop.Vy = 0; }                       // the last slow creep is cut short: it adds nothing to the film
            Save(g => Drop(g, -1, Side.Left), mx, my, false);
            if (drop.Speed == 0) break;
        }
        for (var i = 0; i < 14; i++) Save(g => Drop(g, -1, Side.Left), mx, my, false);
        // 4. the pointer goes to the resting drop, picks it up and flings it at the top edge
        for (var i = 0; i < 30; i++) { var k = (i + 1) / 30.0; var (sx, sy) = (mx, my); Save(g => Drop(g, -1, Side.Left), sx + (drop.X - sx) * k, sy + (drop.Y - sy) * k, false); if (i == 29) { mx = drop.X; my = drop.Y; } }
        for (var i = 0; i < 14; i++) { mx += 7 * scale; my -= (3 + i * 1.1) * scale; drop.Follow(mx, my, dt, bounds); Save(g => Drop(g, -1, Side.Left), mx, my, true); }
        drop.Vx = 420 * scale; drop.Vy = -1900 * scale;
        var wall = Side.Top; var splash = -1f;
        for (var i = 0; i < 200 && splash < 1f; i++)
        {
            if (splash >= 0) splash += (float)(dt / 0.45);
            else if (drop.Step(dt, bounds, free) == DropEvent.Splash) { splash = 0; wall = drop.HitSide; }
            var s = Math.Min(splash, 0.999f); Save(g => Drop(g, s, wall), mx, my, false);
        }
        // 5. it is the bar on that edge now: it swells out once and settles
        float t = 0, v = 4f;
        for (var i = 0; i < 110; i++)
        {
            for (var sub = 0; sub < 4; sub++) { v += (38f * (0 - t) - 10.5f * v) * (float)dt / 4; t += v * (float)dt / 4; }
            if (Math.Abs(t) < 0.002f && Math.Abs(v) < 0.02f) { t = 0; v = 0; }
            var (tt, vv) = (Math.Max(t, 0f), v); Save(g => Bar(g, wall, tt, vv, wall.IsVertical() ? drop.Y : drop.X), mx, my, false);
        }
        File.WriteAllLines(prefix + "-pointer.txt", pointer);
    }

    /// Records an open/close animation as PNG frames without opening a window.
    internal static void Record(string prefix, Side side, float scale, bool peek, string data)
    {
        var look = new Painter.Look(1f, false, !data.EndsWith("+plain"), peek ? 0.4f : 1f, side, Outline: SnapOutline());   // data=<variant>+plain records the Gauges mode instead of slim; USAGEBAR_OUTLINE as for --snapshot
        if (data.EndsWith("+plain")) data = data[..^6];
        var underRec = Environment.GetEnvironmentVariable("USAGEBAR_NONAMES");
        if (underRec is "1" or "2") look = look with { Names = false, Numbers = underRec == "1" };
        var usage = Rows(DemoData(data));
        var m = Painter.Metrics.For(scale, usage, look.Names, look.Numbers, EnvPlace(side), safe: look.Safe);
        var forecasts = new Dictionary<string, string> { ["claude"] = Format.Forecast(TimeSpan.FromHours(25)) };
        var (fw, fh, _) = Painter.Canvas(m, 1.15f, look);
        float t = 0, v = 0, target = 0; var frame = 0; const float dt = 1f / 60;
        void Run(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                var opening = target > t; float k = opening ? 50f : 24f, c = opening ? 7.5f : 9.6f;
                for (var sub = 0; sub < 4; sub++) { v += (k * (target - t) - c * v) * dt / 4; t += v * dt / 4; }
                if (Math.Abs(target - t) < 0.002f && Math.Abs(v) < 0.02f) { t = target; v = 0; }
                var (w, h, _) = Painter.Canvas(m, t, look);
                using var part = new RawBitmap(w, h);
                using (var g = Graphics.FromImage(part.Bitmap)) Painter.Draw(g, part.Bits, w, h, m, t, v, usage, true, DateTimeOffset.Now, forecasts, look, crisp: v == 0);
                using var full = new Bitmap(fw, fh, PixelFormat.Format32bppPArgb);
                using (var fg = Graphics.FromImage(full))
                    fg.DrawImageUnscaled(part.Bitmap, side switch { Side.Right => fw - w, Side.Left => 0, _ => (fw - w) / 2 }, side switch { Side.Bottom => fh - h, Side.Top => 0, _ => (fh - h) / 2 });
                full.Save($"{prefix}-{frame++:0000}.png", ImageFormat.Png);
            }
        }
        Run(18); target = peek ? 0.4f : 1f; Run(108); target = 0; Run(114);
    }

    /// Draws the bar to PNG files without creating a window: prefix-collapsed.png and prefix-expanded.png (transparent background).
    internal static void Snapshot(string prefix, string variant, float scale)
    {
        if (variant is "panel" or "customize")
        {
            // USAGEBAR_SIDE, USAGEBAR_PLACE, USAGEBAR_NONAMES, USAGEBAR_SAFE, USAGEBAR_DATA and USAGEBAR_HOT ("text:claude", "ring:codex") choose what is shown
            string? Env(string name) => Environment.GetEnvironmentVariable(name);
            var textMode = Env("USAGEBAR_NONAMES");
            var demo = new BarSettings { OpacityPercent = 80, SizePercent = 85, ColorBlindSafe = Env("USAGEBAR_SAFE") == "1", LimitNames = textMode is not ("1" or "2"), ShowNumbers = textMode != "2" };
            if (Enum.TryParse<TextPlace>(Env("USAGEBAR_PLACE"), true, out var place)) demo.TextPlace = place;
            demo.Normalize();
            if (Env("USAGEBAR_OUTLINE") == "off") demo.Outline = false;      // the settings pictures show the outline as a new user has it, unless asked not to
            if (Env("USAGEBAR_OFF") is { Length: > 0 } off) UsageBar.Core.ProviderView.ToggleProvider(demo.Providers, off);     // a provider switched off, to show its "+" pill
            var shown = DemoData(Env("USAGEBAR_DATA") ?? "limits");
            var mixed = Env("USAGEBAR_MIX") == "1"; if (mixed) demo.ShowForecast = false;      // two of the four yes/no settings off, to show both states
            var model = new SettingsModel(demo, () => !mixed, _ => { }, () => shown);
            // Snapshot names: "panel" is the Behavior tab, "customize" is Look.
            var side = Enum.TryParse<Side>(Env("USAGEBAR_SIDE"), true, out var sd) ? sd : Side.Right;
            if (int.TryParse(Env("USAGEBAR_SIZE"), out var sizeAsked)) demo.SizePercent = sizeAsked;
            PreviewPainter paint = (Graphics g, Area box, float k, out Area bar) => PaintPreview(g, box, k, ProviderView.Select(shown, demo.Providers), demo, side, out bar);
            if (Env("USAGEBAR_PARTCHECK") == "1")
            {
                var checks = new List<string>();
                foreach (var tab in new[] { 1, 0 }) { demo.PanelTab = tab; checks.Add(SettingsPanel.PartCheck(scale, model, paint)); }
                File.WriteAllLines(prefix + "-partcheck.txt", checks);
                return;
            }
            demo.PanelTab = variant == "panel" ? 1 : 0; model.Update = Env("USAGEBAR_UPDATE");
            (string, string)? hot = Env("USAGEBAR_HOT") is { } h && h.Split(':') is { Length: 2 } parts ? (parts[0], parts[1]) : null;
            SettingsPanel.Snapshot(prefix + (variant == "panel" ? "-panel.png" : "-customize.png"), scale, model, variant == "panel" ? "forecast" : null, Env("USAGEBAR_PICKER"), paint, hot, side);
            return;
        }
        if (variant == "drop")
        {
            var px = Painter.DropCanvas(scale);
            var frames = new (string Name, Painter.DropState State)[]
            {
                ("rest", new(0, 0, -1, Side.Left, true)), ("slow", new(-700, 200, -1, Side.Left, true)), ("fast", new(-3000, 900, -1, Side.Left, true)),
                ("up", new(400, -2600, -1, Side.Left, true)),
                ("splash05", new(0, 0, 0.05f, Side.Left, true)), ("splash20", new(0, 0, 0.2f, Side.Left, true)), ("splash40", new(0, 0, 0.4f, Side.Left, true)),
                ("splash60", new(0, 0, 0.6f, Side.Left, true)), ("splash80", new(0, 0, 0.8f, Side.Left, true)), ("splash98", new(0, 0, 0.98f, Side.Left, true)),
                ("top40", new(0, 0, 0.4f, Side.Top, false)), ("top95", new(0, 0, 0.95f, Side.Top, false)),
            };
            foreach (var (name, state) in frames)
            {
                using var drop = new RawBitmap(px, px);
                using (var g = Graphics.FromImage(drop.Bitmap)) Painter.DrawDrop(g, drop.Bits, px, scale, DemoData("ok"), true, Painter.Look.Default with { Outline = SnapOutline() }, state, crisp: true);
                drop.Bitmap.Save(prefix + "-" + name + ".png", ImageFormat.Png);
            }
            return;
        }
        if (variant == "tray")
        {
            foreach (var px in new[] { 16, 20, 24, 32, 48 })
            {
                using var icon = Painter.TrayRings(DemoData("ok"), true, px, false); icon.Save($"{prefix}-tray{px}.png", ImageFormat.Png);
            }
            return;
        }
        var slimKind = variant.EndsWith("+slim") ? 1 : variant.EndsWith("+peek") ? 2 : 0;      // any data variant can be drawn in a slim mode
        if (slimKind > 0) variant = variant[..^5];
        var snapSide = Side.Right;
        foreach (var (word, sd) in new[] { ("left", Side.Left), ("top", Side.Top), ("bottom", Side.Bottom) })
            if (variant.StartsWith(word)) { snapSide = sd; variant = variant.Length > word.Length ? variant[word.Length..] : "ok"; }
        var look = variant == "mono" ? new Painter.Look(1f, true) : variant == "faded" ? new Painter.Look(0.55f, false) : variant == "clear" ? new Painter.Look(0f, false) : variant == "slim" ? new Painter.Look(1f, false, true) : variant == "peek" ? new Painter.Look(1f, false, true, 0.4f) : Painter.Look.Default;
        look = look with { Side = snapSide, Outline = SnapOutline() };
        if (slimKind > 0) look = look with { Slim = true, Peek = slimKind == 2 ? 0.4f : 1f };
        if (Environment.GetEnvironmentVariable("USAGEBAR_SAFE") == "1") look = look with { Safe = true };
        var under = Environment.GetEnvironmentVariable("USAGEBAR_NONAMES");   // 1: numbers only, 2: rings only
        if (under is "1" or "2") look = look with { Names = false, Numbers = under == "1" };   // looks check for the numbers-only small view
        // "reordered": the rings switched on in another order than the provider's own (Week inside, then 5h) and Fable off the rings
        var data = variant == "reordered"
            ? ProviderView.Select(DemoData("limits"), [new ProviderPref { Id = "claude", Order = ["weekly", "session"], Hidden = ["weekly:fable"] }, new ProviderPref { Id = "codex" }])
            : Rows(DemoData(variant));
        var m = Painter.Metrics.For(scale, data, look.Names, look.Numbers, EnvPlace(snapSide), safe: look.Safe);
        var forecasts = variant is "ok" or "low" ? new Dictionary<string, string> { ["claude"] = Format.Forecast(TimeSpan.FromHours(25)) } : [];
        foreach (var (name, t, vel) in new[] { ("collapsed", 0f, 0f), ("early", 0.2f, 0f), ("mid", 0.45f, 0f), ("late", 0.7f, 0f), ("expanded", 1f, 0f), ("peekstop", 0.4f, 0f), ("c90", 0.9f, -2f), ("c80", 0.8f, -3f), ("c70", 0.7f, -3f), ("c60", 0.6f, -3f), ("c50", 0.5f, -3f), ("c40", 0.4f, -3f), ("c30", 0.3f, -3f), ("flow-open", 0.5f, 4.5f), ("flow-late", 0.85f, 3f), ("overshoot", 1.12f, -1.2f), ("flow-close", 0.5f, -3.5f) })
        {
            var (width, height, _) = Painter.Canvas(m, t, look);
            using var picture = new RawBitmap(width, height);
            using (var g = Graphics.FromImage(picture.Bitmap))
                Painter.Draw(g, picture.Bits, width, height, m, t, vel, data, true, DateTimeOffset.Now, forecasts, look, crisp: true);
            picture.Bitmap.Save(prefix + "-" + name + ".png", ImageFormat.Png);
        }
    }

    // ---- window messages -------------------------------------------------------------------------------------------

    /// One failed message (a paint, a timer tick, a click) must not close the app: it is written to the crash log and the window carries on.
    private nint WindowProc(nint hwnd, uint msg, nuint wparam, nint lparam)
    {
        try { return Handle(hwnd, msg, wparam, lparam); }
        catch (Exception e)
        {
            Program.Log($"bar window, message 0x{msg:X}", e);
            return Native.DefWindowProcW(hwnd, msg, wparam, lparam);
        }
    }

    private nint Handle(nint hwnd, uint msg, nuint wparam, nint lparam)
    {
        switch (msg)
        {
            case Native.WM_MOUSEACTIVATE: return 3; // MA_NOACTIVATE: never steal focus
#if DEBUG
            // An isolated debug copy can exercise the window's exception handler.
            case 0x8000 + 0x77 when Environment.GetEnvironmentVariable("USAGEBAR_DIR") is { Length: > 0 }: throw new InvalidOperationException("fault test");
#endif
            case Native.WM_MOUSEMOVE: OnMouseMove(lparam); return 0;
            case Native.WM_LBUTTONDOWN: OnLeftDown(lparam); return 0;
            case Native.WM_LBUTTONUP: OnLeftUp(lparam); return 0;
            case Native.WM_LBUTTONDBLCLK: if (ActionAt(lparam) == Painter.BarAction.None) StartRefresh(manual: true); return 0;
            case Native.WM_CAPTURECHANGED: _actionDown = Painter.BarAction.None; break;
            case Native.WM_RBUTTONUP: OpenPanel(fromTray: false); return 0;
            case Native.WM_TIMER: OnTimer(wparam); return 0;
            case Native.WM_SHOWWINDOW when wparam == 0 && ShouldBeShown(): Native.PostMessageW(hwnd, MsgReshow, 0, 0); break;   // hidden by Show Desktop or similar
            case MsgReshow: Reshow(); return 0;
            case MsgFetched: OnFetched(); return 0;
            case MsgTray: OnTray((uint)(lparam & 0xFFFF)); return 0;
            case MsgCreds: Native.SetTimer(hwnd, TimerCreds, 3000, 0); return 0;   // debounce: the CLI writes the file in bursts
            case Native.WM_DISPLAYCHANGE or Native.WM_DPICHANGED or Native.WM_SETTINGCHANGE: if (!_dragging) UpdateBlocked(); KeepDropOnScreen(); Render(); TrayUpdate(); return 0;
            case Native.WM_POWERBROADCAST when wparam is 0x12 or 0x7: // resumed from sleep: the network needs a moment
                Native.SetTimer(hwnd, TimerRefresh, 8000, 0); return 1;
            case Native.WM_DESTROY: _panel.Destroy(); Native.PostQuitMessage(0); return 0;
        }
        if (msg == _taskbarCreated && msg != 0) { TrayUpdate(add: true); return 0; }
        return Native.DefWindowProcW(hwnd, msg, wparam, lparam);
    }

    private static (int X, int Y) Xy(nint lparam) => ((short)(lparam & 0xFFFF), (short)((lparam >> 16) & 0xFFFF));

    private Painter.BarAction _actionDown;

    private Painter.BarAction ActionAt(nint lparam)
    {
        if (_float || _t < 0.6f) return Painter.BarAction.None;
        var (x, y) = Xy(lparam); var (_, m) = WorkArea();
        var look = LookFor(ShownSide); var (cw, ch, _) = Painter.Canvas(m, _t, look);
        return Painter.ActionAt(m, _t, look, cw, ch, x, y);
    }

    private void OnLeftDown(nint lparam)
    {
        if (_float) { GrabDrop(ScreenPoint(lparam)); return; }
        _actionDown = ActionAt(lparam);
        if (_actionDown != Painter.BarAction.None) { Native.SetCapture(_hwnd); return; }
        _downAt = ScreenPoint(lparam); _pressed = true;
        BeginDrag(_downAt);
    }

    private void OnLeftUp(nint lparam)
    {
        if (_float) { ReleaseDrop(); return; }
        if (_actionDown != Painter.BarAction.None)
        {
            var action = _actionDown;
            _actionDown = Painter.BarAction.None; Native.ReleaseCapture();
            if (action == ActionAt(lparam))
            {
                if (action == Painter.BarAction.Refresh) StartRefresh(manual: true);
                else OpenPanel(fromTray: false);
            }
            return;
        }
        EndDrag();
        if (!_pressed) return;
        _pressed = false;
        var up = ScreenPoint(lparam);
        // A press that barely moved is a click: in slim + click mode it flips between the gauges and the details.
        if (ClickMode && _t > 0.2f && Math.Abs(up.X - _downAt.X) < 5 && Math.Abs(up.Y - _downAt.Y) < 5) { _detail = !_detail; SetTarget(OpenTarget); }
    }

    private POINT _downAt; private bool _pressed;

    private void OnMouseMove(nint lparam)
    {
        if (_float)
        {
            if (!_held) return;
            _pointer = ScreenPoint(lparam);
            if (Math.Abs(_pointer.X - _downAt.X) > 5 || Math.Abs(_pointer.Y - _downAt.Y) > 5) _dropMoved = true;
            return;
        }
        if (_dragging) { DragTo(ScreenPoint(lparam)); return; }
        _hover.Update(true, DateTimeOffset.Now);
        SetTarget(OpenTarget);
        Native.SetTimer(_hwnd, TimerHover, 100, 0);   // while open, watch where the pointer is (no reliance on leave messages)
    }

    private void OnHoverTick()
    {
        if (_float) { Native.KillTimer(_hwnd, TimerHover); return; }
        Native.GetCursorPos(out var p); Native.GetWindowRect(_hwnd, out var r);
        var inside = _dragging || _settings.AlwaysOpen || _panel.IsOpen || (p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom);
        if (_hover.Update(inside, DateTimeOffset.Now)) return;
        Native.KillTimer(_hwnd, TimerHover); _detail = false; SetTarget(0);
    }

    private void OnTimer(nuint id)
    {
        switch (id)
        {
            case TimerSpring: Step(); break;
            case TimerDrop: DropTick(); break;
            case TimerHover: OnHoverTick(); break;
            case TimerRefresh: StartRefresh(); break;
            case TimerHouse: Housekeeping(); break;
            case TimerCrisp:
                Native.KillTimer(_hwnd, TimerCrisp);
                // Fast frames are drawn while anything moves; once it has been still for a moment, redraw once at 3x for smooth text.
                if (_float ? _held || _splash >= 0 || _drop.Speed > 0 : _dragging || Math.Abs(_target - _t) > 0.002f || Math.Abs(_v) > 0.02f) Native.SetTimer(_hwnd, TimerCrisp, 150, 0);
                else { Render(crisp: true); Tidy(); Native.SetTimer(_hwnd, TimerTrim, 5000, 0); }
                break;
            case TimerTrim:
                Native.KillTimer(_hwnd, TimerTrim);
                if (_panel.IsOpen) Native.SetTimer(_hwnd, TimerTrim, 5000, 0); else { FreeSurface(); TrimMemory(); }
                break;
            case TimerAlive: if (ShouldBeShown() && !Native.IsWindowVisible(_hwnd)) Reshow(); break;
            case TimerCreds:
                Native.KillTimer(_hwnd, TimerCreds);
                if (_usage.Any(u => u.Status != ProviderStatus.Ok)) StartRefresh();   // a CLI renewed its login: recover at once
                break;
        }
    }

    // ---- spring animation: the timer only runs while something moves ------------------------------------------------

    private const float PeekT = 0.4f;   // animation position of the "gauges only" step in slim + click mode
    private bool _detail;               // slim + click: the details are open (after a click)
    private bool ClickMode => _settings.SlimIdle && _settings.DetailsOnClick;
    private float PeekFor => ClickMode ? PeekT : 1f;
    /// Where the bar goes when it is open: everything, or in slim + click mode the gauges until the user clicks.
    private float OpenTarget => ClickMode && !_detail ? PeekT : 1f;

    /// Starts the spring timer even when the goal did not change (after the position was set by hand).
    private void Kick() { _lastTick = _clock.ElapsedTicks; Native.SetTimer(_hwnd, TimerSpring, 15, 0); }

    private void SetTarget(float target)
    {
        if (_target == target) return;
        _target = target;
        _lastTick = _clock.ElapsedTicks;
        Native.SetTimer(_hwnd, TimerSpring, 15, 0);
    }

    private void Step()
    {
        if (_float) { Native.KillTimer(_hwnd, TimerSpring); return; }
        var now = _clock.ElapsedTicks;
        var dt = Math.Min(0.05f, (now - _lastTick) / (float)Stopwatch.Frequency); _lastTick = now;

        var opening = _target > _t;   // growing: soft and a little bouncy; shrinking: calm
        // A slim bar closes more slowly still, so its drain into the edge can be seen.
        float stiffness = opening ? 50f : _settings.SlimIdle ? 24f : 38f, damping = opening ? 7.5f : _settings.SlimIdle ? 9.6f : 10.5f;

        if (_settings.MotionSpeed == 1) { stiffness = 120f; damping = opening ? 14f : 19.5f; }
        if (_settings.MotionSpeed == 2) { _t = _target; _v = 0; }
        else if (_settings.MotionSpeed == 1)
        {
            // in steps of at most 5 ms: this spring is too stiff for one step of a slow frame
            for (var left = dt; left > 1e-5f;) { var h = Math.Min(left, 0.005f); left -= h; _v += (stiffness * (_target - _t) - damping * _v) * h; _t += _v * h; }
        }
        else { _v += (stiffness * (_target - _t) - damping * _v) * dt; _t += _v * dt; }
        var settled = Math.Abs(_target - _t) < 0.002f && Math.Abs(_v) < 0.02f;
        if (settled) { _t = _target; _v = 0; Native.KillTimer(_hwnd, TimerSpring); }
        Render();
    }

    // ---- drag to move up or down ------------------------------------------------------------------------------------

    /// The pointer in screen coordinates for a mouse message: the window's origin plus the message's client point. This equals the cursor
    /// at dispatch time and, unlike GetCursorPos, also works for posted test messages on a private desktop.
    private POINT ScreenPoint(nint lparam)
    {
        Native.GetWindowRect(_hwnd, out var r);
        return new POINT { X = r.Left + (short)(lparam & 0xFFFF), Y = r.Top + (short)((lparam >> 16) & 0xFFFF) };
    }

    private void BeginDrag(POINT p)
    {
        if (_settings.LockPosition) return;
        UpdateBlocked();
        _dragging = true; _dragSide = EffectiveSide(); _dragStartY = _dragSide.IsVertical() ? p.Y : p.X; _dragStartFraction = _settings.TopFraction;
        Native.SetCapture(_hwnd);
    }

    private void DragTo(POINT p)
    {
        var (work, m) = WorkArea();
        int Full() => Painter.Canvas(m, 1f, LookFor(_dragSide)).Full;
        int Pos() => _dragSide.IsVertical() ? p.Y : p.X;            // the pointer along the current edge
        // Pulled away from the edge (clearly outward, not just a wobble while sliding along it): the bar comes off as a drop.
        if (!_settings.LockSide)
        {
            var away = _dragSide switch { Side.Right => _downAt.X - p.X, Side.Left => p.X - _downAt.X, Side.Top => p.Y - _downAt.Y, _ => _downAt.Y - p.Y };
            var along = Math.Abs(Pos() - (_dragSide.IsVertical() ? _downAt.Y : _downAt.X));
            if (away > 64 * m.Scale && away > along * 0.5) { Detach(p); return; }
        }
        var span = (_dragSide.IsVertical() ? work.Bottom - work.Top : work.Right - work.Left) - Full();
        if (span > 0) _settings.TopFraction = Math.Clamp(_dragStartFraction + (Pos() - _dragStartY) / (double)span, 0, 1);
        Render();
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false; Native.ReleaseCapture();
        // The side is committed only if it is still free now (the taskbar may have moved while dragging).
        UpdateBlocked();
        if (!_settings.LockSide && (_blocked & _dragSide.Flag()) == 0) _settings.Side = _dragSide;
        _settings.Save(SettingsPath);
        Render();
    }

    // ---- data -------------------------------------------------------------------------------------------------------

    private void StartRefresh(bool manual = false)
    {
        if (_demo) return;
        if (_refreshing) return;
        _refreshing = true;
        Task.Run(async () =>
        {
            try { var result = await _service.FetchAllAsync(force: manual).ConfigureAwait(false); lock (_lock) _pending = result; }
            catch (Exception) { /* a failed poll keeps the old numbers; the next tick tries again */ }
            // once a day, with a poll: is a newer release out? (one small request to GitHub; see UpdateCheck)
            try
            {
                if (_updateAsked != DateTimeOffset.MaxValue && DateTimeOffset.Now - _updateAsked >= UpdateCheck.Every)
                {
                    _updateAsked = DateTimeOffset.Now;
                    var newer = await UpdateCheck.CheckAsync(new HttpUsageClient(), Program.Version).ConfigureAwait(false);
                    lock (_lock) _updateFound = newer;
                }
            }
            catch (Exception) { /* no answer: nothing is offered */ }
            finally { _refreshing = false; Native.PostMessageW(_hwnd, MsgFetched, 0, 0); }
        });
    }

    private void OnFetched()
    {
        IReadOnlyList<ProviderUsage>? fresh;
        lock (_lock) { fresh = _pending; _pending = null; _model.Update = _updateFound ?? _model.Update; }
        if (fresh is null) { ScheduleNext(UsageService.DefaultRetry); return; }   // the poll itself broke: try again in a minute, not after the whole interval
        _usage = fresh.Select(f => ProviderUsage.Merge(_usage.FirstOrDefault(o => o.Id == f.Id), f)).ToList();
        UsageCache.Save(CachePath, _usage);
        _history.Add(_usage, DateTimeOffset.Now); _history.Save(HistoryPath);
        RebuildForecasts();
        ScheduleNext(_usage.Select(u => u.RetryIn).Where(r => r is not null).Min());
        TrayUpdate();
        Render();
    }

    /// Next poll: the chosen interval, or sooner when a provider asked us to retry after a short wait.
    private void ScheduleNext(TimeSpan? retry)
    {
        var next = TimeSpan.FromMinutes(_settings.IntervalMinutes);
        if (retry is { } r && r < next) next = r < UsageService.MinRetry ? UsageService.MinRetry : r;
        Native.SetTimer(_hwnd, TimerRefresh, (uint)next.TotalMilliseconds, 0);
    }

    /// What is drawn everywhere (bar, drop, tray icon, tooltip, forecast): the providers the user switched on, in their order, each with
    /// the limits chosen for the small view.
    /// Kept for up to a second: an animation asks for it several times a frame, and building it each time made about 4 KB of
    /// garbage per call (near 1 MB a second while something moved). Built afresh when new numbers arrive or a setting changes.
    private IReadOnlyList<ProviderUsage> Rows(DateTimeOffset now)
    {
        var tick = Environment.TickCount64;
        if (_rows is null || !ReferenceEquals(_rowsOf, _usage) || tick - _rowsAt >= 1000)
        { _rows = ProviderView.Select(_usage.Select(u => u.AsOf(now)).ToList(), _settings.Providers); _rowsOf = _usage; _rowsAt = tick; }
        return _rows;
    }
    private IReadOnlyList<ProviderUsage>? _rows; private IReadOnlyList<ProviderUsage>? _rowsOf; private long _rowsAt;
    private static IReadOnlyList<ProviderUsage> Rows(IReadOnlyList<ProviderUsage> demo) => ProviderView.Select(demo, ProviderView.Normalize(null));

    private void RebuildForecasts()
    {
        var now = DateTimeOffset.Now; var result = new Dictionary<string, string>();
        if (_settings.ShowForecast)
            foreach (var u in Rows(now).Where(u => u.Status == ProviderStatus.Ok && u.Primary is not null))
            {
                var p = u.Primary!;
                if (Forecast.TimeToLimit(_history.Samples(u.Id, p.Label), now, p.ResetsAt) is { } eta)
                    result[u.Id] = Format.Forecast(eta);
            }
        _forecasts = result;
    }

    private void WatchLogins()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var (dir, file) in new[] { (Path.Combine(home, ".claude"), ".credentials.json"), (Path.Combine(home, ".codex"), "auth.json") })
        {
            if (!Directory.Exists(dir)) continue;
            var watcher = new FileSystemWatcher(dir, file) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
            FileSystemEventHandler changed = (_, _) => Native.PostMessageW(_hwnd, MsgCreds, 0, 0);
            watcher.Changed += changed; watcher.Created += changed;
            watcher.Renamed += (_, _) => Native.PostMessageW(_hwnd, MsgCreds, 0, 0);
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
    }

    private void Housekeeping()
    {
        // A fullscreen game or presentation hides the bar (the tray rings stay). Otherwise keep the bar above the taskbar.
        KeepDropOnScreen();
        if (!_dragging && UpdateBlocked()) Render();   // the taskbar moved: use the assigned side again if it is free, a fallback if not
        var hide = _settings.HideInFullscreen && FullscreenAppInFront();
        if (hide != _fullscreenHidden) { _fullscreenHidden = hide; ApplyVisibility(); }
        else if (ShouldBeShown() && _settings.KeepOnTop) Native.SetWindowPos(_hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 /* NOSIZE|NOMOVE|NOACTIVATE */);
        PanelsInFront();
    }

    /// The settings window is always in front of the bar where they overlap, whichever has the focus. Called
    /// after anything that can put the bar on top again.
    private void PanelsInFront() => _panel.StayInFront();

    /// True when the window in front covers a whole monitor and is not the desktop or the taskbar.
    /// (Windows' own "busy" flag is also set for plain maximized apps and for Show Desktop, so it is not used on its own.)
    private bool FullscreenAppInFront()
    {
        var fg = Native.GetForegroundWindow();
        // Only what happens on the bar's own monitor counts: a game on one screen does not hide a bar on another.
        var fgMon = fg == 0 ? 0 : Native.MonitorFromWindow(fg, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (fgMon != 0 && fgMon != _home.Handle) return false;
        if (Native.SHQueryUserNotificationState(out var state) == 0 && state is 3 or 4) return true;   // D3D fullscreen game, presentation mode
        if (fg == 0 || fg == _hwnd) return false;
        var name = new System.Text.StringBuilder(64); Native.GetClassNameW(fg, name, 64);
        if (!Native.GetWindowRect(fg, out var r)) return false;
        var info = new MONITORINFO { Size = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!Native.GetMonitorInfoW(fgMon, ref info)) return false;
        return Fullscreen.Covers(new Box(r.Left, r.Top, r.Right, r.Bottom), new Box(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom), name.ToString());
    }

    private bool ShouldBeShown() => _settings.BarVisible && !_fullscreenHidden;

    private void Reshow()
    {
        if (!ShouldBeShown()) return;
        Native.ShowWindow(_hwnd, 4 /* SW_SHOWNOACTIVATE */);
        ApplyTopmost();
        Render();
        PanelsInFront();
    }

    private void ApplyVisibility() { Native.ShowWindow(_hwnd, _settings.BarVisible && !_fullscreenHidden ? 4 /* SW_SHOWNOACTIVATE */ : 0); PanelsInFront(); }

    // ---- tray icon: two rings and a tooltip -------------------------------------------------------------------------

    private void TrayUpdate(bool add = false)
    {
        var size = Math.Max(16, Native.GetSystemMetrics(49) /* SM_CXSMICON */);
        using var rings = Painter.TrayRings(Rows(DateTimeOffset.Now), _settings.ShowRemaining, size, _settings.MonoColors, _settings.ColorBlindSafe);
        var icon = rings.GetHicon();
        var data = TrayData();
        data.Flags = 1 | 2 | 4; data.Icon = icon; data.Tip = TrayTip();
        Native.Shell_NotifyIconW(add ? 0u : 1u, ref data);
        if (_trayIcon != 0) Native.DestroyIcon(_trayIcon);
        _trayIcon = icon;
    }

    private void TrayRemove() { var data = TrayData(); Native.Shell_NotifyIconW(2, ref data); if (_trayIcon != 0) Native.DestroyIcon(_trayIcon); }

    private NOTIFYICONDATAW TrayData() => new()
    {
        Size = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(), Hwnd = _hwnd, Id = 1, CallbackMessage = MsgTray, Tip = "", Info = "", InfoTitle = "",
    };

    private string TrayTip()
    {
        var now = DateTimeOffset.Now;
        var word = Format.Caption(_settings.ShowRemaining);
        var lines = Rows(now).Select(u =>
        {
            var p = u.Primary;
            if (p is null) return $"{u.Name}: {Format.Status(u).Headline}";
            string Pct(UsageWindow w) => Format.Value(w, _settings.ShowRemaining);
            var status = Format.Status(u).Headline; var tail = status.Length > 0 ? " · " + status : "";
            return u.Shown.Count > 1 ? $"{u.Name} {word}: {string.Join(", ", u.Shown.Select(w => $"{w.Label} {Pct(w)}"))}{tail}"
                                     : $"{u.Name}: {Pct(p)} {word} ({p.Label}){tail}";
        });
        var tip = "Usage Bar\n" + string.Join("\n", lines);
        return tip.Length > 127 ? tip[..127] : tip;
    }

    private void OnTray(uint ev)
    {
        if (ev == Native.WM_LBUTTONUP) { _settings.BarVisible = !_settings.BarVisible; _settings.Save(SettingsPath); ApplyVisibility(); Render(); }
        else if (ev == Native.WM_RBUTTONUP) OpenPanel(fromTray: true);
    }

    // ---- drawing ----------------------------------------------------------------------------------------------------

    // ---- docking: which edge the bar uses --------------------------------------------------------------------------

    private Sides _blocked;                  // sides taken by the taskbar (re-read on start, display changes, every housekeeping tick and drag start)
    private Side _dragSide;                  // the side shown while dragging; written to the settings only on release, and only if still free

    private Side EffectiveSide() => DockPlanner.Effective(_settings.Side, _blocked);
    private Side ShownSide => _dragging ? _dragSide : EffectiveSide();

    // ---- monitors ---------------------------------------------------------------------------------------------------
    // The bar lives on one monitor, its "home": the one at the point saved in the settings (the main one when none is saved or no
    // monitor is there now). It is looked up at start, on display changes, when a drag starts and on every housekeeping tick, and kept:
    // drawing asks nothing of Windows. A flying drop asks where it is on each tick (see Fly).

    private readonly record struct Screen(nint Handle, Box Monitor, Box Work, uint Dpi, bool Primary);
    private Screen _home;

    private static Screen ScreenOf(nint mon)
    {
        var info = new MONITORINFO { Size = (uint)Marshal.SizeOf<MONITORINFO>() };
        Native.GetMonitorInfoW(mon, ref info);
        if (Native.GetDpiForMonitor(mon, 0 /* effective */, out var dpi, out _) != 0 || dpi == 0) dpi = 96;
        return new Screen(mon, Bx(info.Monitor), Bx(info.Work), dpi, (info.Flags & 1) != 0);
    }

    private static Screen MainScreen() => ScreenOf(Native.MonitorFromPoint(default, 1 /* MONITOR_DEFAULTTOPRIMARY */));

    private Screen FindHome() =>
        _settings.ScreenX is { } x && _settings.ScreenY is { } y && Native.MonitorFromPoint(new POINT { X = x, Y = y }, 0 /* MONITOR_DEFAULTTONULL */) is var mon and not 0
            ? ScreenOf(mon) : MainScreen();

    /// The sides of a monitor a taskbar takes.
    private Sides BlockedOn(Screen screen)
    {
        var extra = Sides.None;
        if (screen.Primary)
        {
            // An auto-hiding taskbar leaves the work area untouched, so ask the shell where it is. (It only knows the main taskbar.)
            var bar = new APPBARDATA { Size = (uint)Marshal.SizeOf<APPBARDATA>() };
            if ((Native.SHAppBarMessage(4 /* ABM_GETSTATE */, ref bar) & 1 /* ABS_AUTOHIDE */) != 0 && Native.SHAppBarMessage(5 /* ABM_GETTASKBARPOS */, ref bar) != 0)
                extra = bar.Edge switch { 0 => Sides.Left, 1 => Sides.Top, 2 => Sides.Right, _ => Sides.Bottom };
        }
        return DockPlanner.Blocked(screen.Monitor, screen.Work, extra);
    }

    /// Re-reads the bar's monitor and its taskbar edge. Returns true when the side that is shown, or the monitor, changed.
    private bool UpdateBlocked()
    {
        var before = ShownSide; var was = _home;
        _seen.Clear();      // what a flying drop remembered about the monitors: read afresh after this
        _home = FindHome(); _blocked = BlockedOn(_home);
        return ShownSide != before || _home.Handle != was.Handle || _home.Monitor != was.Monitor;
    }

    private static Box Bx(RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private Box MonitorBox() => _home.Monitor;

    /// Drawn pixels per design unit on the home monitor: its DPI and the size setting.
    private float Scale => _home.Dpi / 96f * (float)_settings.SizeFactor;

    private (RECT Work, Painter.Metrics M) WorkArea()
    {
        var w = _home.Work;
        return (new RECT { Left = w.Left, Top = w.Top, Right = w.Right, Bottom = w.Bottom },
            Painter.Metrics.For(Scale, Rows(DateTimeOffset.Now), _settings.LimitNames, _settings.ShowNumbers, _settings.TextPlace, _settings.ShowRemaining, _settings.ColorBlindSafe));
    }

    private Painter.Look LookFor(Side side) => new(_settings.OpacityPercent / 100f, _settings.MonoColors, _settings.SlimIdle, PeekFor, side, _settings.LimitNames, _settings.ShowNumbers, _settings.ColorBlindSafe, _settings.OutlineTint);

    private void Render(bool crisp = false)
    {
        if (_float) { RenderDrop(crisp); return; }
        var (work, m) = WorkArea();
        var side = ShownSide; var look = LookFor(side);
        // The position is the centre of the full-size bar, so the sliver and the open bar grow and shrink around the same point.
        var (width, height, full) = Painter.Canvas(m, _t, look);
        var place = DockGeometry.Place(side, _settings.TopFraction, MonitorBox(), Bx(work), side.IsVertical() ? width : height, side.IsVertical() ? height : width, full);
        var x = place.Left; var y = place.Top;

        var now = DateTimeOffset.Now;
        var shown = Rows(now);

        Present(x, y, width, height, (g, bits) => Painter.Draw(g, bits, width, height, m, _t, _v, shown, _settings.ShowRemaining, now, _forecasts, look, crisp));
        if (!crisp) { Native.SetTimer(_hwnd, TimerCrisp, 150, 0); Native.KillTimer(_hwnd, TimerTrim); }
    }

    /// Collect short-lived paint buffers after movement or repainting stops, not during animation.
    internal static void Tidy() => GC.Collect();

    /// The bar has been still for a few seconds: hand back what the last animation used. One full collection, then let Windows take
    /// the pages that are no longer touched (they come back on demand). An idle bar should cost as little memory as it can.
    private static void TrimMemory()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), -1, -1);
    }

    /// Paints into the see-through surface and puts it on the screen at (x, y). With `crop`, only the part inside that box is shown.
    private void Present(int x, int y, int width, int height, Action<Graphics, nint> paint, Box? crop = null)
    {
        // The picture's memory is kept from one frame to the next while the size stays the same (a moving drop, a bar sliding along
        // its edge), and handed back when the bar has come to rest (FreeSurface, from the trim).
        if (_surfDc == 0 || width != _surfW || height != _surfH)
        {
            FreeSurface();
            var header = new BITMAPINFOHEADER { Size = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
            var dc = Native.GetDC(0); _surfDc = Native.CreateCompatibleDC(dc);
            _surfDib = Native.CreateDIBSection(dc, ref header, 0, out _surfBits, 0, 0); Native.ReleaseDC(0, dc);
            _surfOld = Native.SelectObject(_surfDc, _surfDib); _surfW = width; _surfH = height;
        }
        using (var bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, _surfBits))
        using (var g = Graphics.FromImage(bitmap)) paint(g, _surfBits);
        var src = new POINT(); var size = new SIZE { W = width, H = height };
        if (crop is { } c)
        {
            int l = Math.Max(x, c.Left), t = Math.Max(y, c.Top), r = Math.Min(x + width, c.Right), bt = Math.Min(y + height, c.Bottom);
            if (r <= l || bt <= t) return;
            src = new POINT { X = l - x, Y = t - y }; size = new SIZE { W = r - l, H = bt - t }; x = l; y = t;
        }
        var pos = new POINT { X = x, Y = y };
        var blend = new BLENDFUNCTION { Op = 0, Flags = 0, Alpha = 255, Format = 1 /* AC_SRC_ALPHA */ };
        Native.UpdateLayeredWindow(_hwnd, 0, ref pos, ref size, _surfDc, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
    }

    private nint _surfDc, _surfDib, _surfOld, _surfBits; private int _surfW, _surfH;
    private void FreeSurface()
    {
        if (_surfDc == 0) return;
        Native.SelectObject(_surfDc, _surfOld); Native.DeleteObject(_surfDib); Native.DeleteDC(_surfDc);
        _surfDc = _surfDib = _surfOld = _surfBits = 0; _surfW = _surfH = 0;
    }

    // ---- the free drop: detach, follow, throw, splash, dock ------------------------------------------------------------

    private const nuint TimerDrop = 8;
    private readonly DropPhysics _drop = new();
    private bool _float, _held, _dropMoved;     // floating as a drop; held by the pointer; moved since it was grabbed (else the press is a click)
    private POINT _pointer;
    private float _splash = -1;                 // 0..1 while the drop splashes into _splashSide, below 0 otherwise
    private Side _splashSide;
    private long _dropTick;

    /// Where the flying or held drop is: the monitor under its centre, the walls that hold it, the sides it may dock on there and
    /// the sides that are open. A side is open where another monitor continues beyond it, level with the drop: that wall moves out
    /// to the far side of the neighbour, so the drop can be carried or thrown across. (Asked of Windows on each tick of a flight only.)
    private (Screen On, Box Walls, Sides Free, Sides Open) Fly()
    {
        int x = (int)Math.Round(_drop.X), y = (int)Math.Round(_drop.Y);
        var (on, blocked) = Seen(Native.MonitorFromPoint(new POINT { X = x, Y = y }, 2 /* MONITOR_DEFAULTTONEAREST */));
        var walls = on.Work; var open = Sides.None;
        foreach (var side in AllSides)
        {
            if (_settings.StayOnScreen) break;      // "This screen": every edge of the monitor is a wall
            var (px, py) = Seams.Probe(side, x, y, on.Monitor);
            var next = Native.MonitorFromPoint(new POINT { X = px, Y = py }, 0 /* MONITOR_DEFAULTTONULL */);
            if (next == 0 || next == on.Handle) continue;
            open |= side.Flag(); walls = Seams.Extend(walls, side, Seen(next).Screen.Work);
        }
        _on = on;
        return (on, walls, DockPlanner.Free(blocked), open);
    }

    /// A monitor's rectangles and taskbar sides, remembered between the ticks of a flight (about 66 a second), so each tick does not
    /// ask Windows and the shell for them again. (No gain could be measured: runs differ more than this saves.) Forgotten whenever the bar re-reads its own
    /// monitor: on display changes and on every housekeeping tick, so a taskbar that moves is noticed within 2 seconds.
    private readonly List<(Screen Screen, Sides Blocked)> _seen = [];
    private (Screen Screen, Sides Blocked) Seen(nint mon)
    {
        foreach (var s in _seen) if (s.Screen.Handle == mon) return s;
        var screen = ScreenOf(mon); var fresh = (screen, BlockedOn(screen));
        _seen.Add(fresh); return fresh;
    }
    private static readonly Side[] AllSides = [Side.Left, Side.Right, Side.Top, Side.Bottom];
    private Screen _on;                         // the monitor the drop is on (set by Fly)
    private (int X, int Y) _dropDrawn = (int.MinValue, 0);      // where a held drop was last drawn

    private void RenderDrop(bool crisp = false)
    {
        var scale = Scale; var px = Painter.DropCanvas(scale); _drop.Radius = Painter.DropRadius(scale);
        var now = DateTimeOffset.Now; var shown = Rows(now);
        var state = new Painter.DropState((float)_drop.Vx, (float)_drop.Vy, _splash, _splashSide, _settings.SlimIdle); var look = LookFor(Side.Right);
        // A splash is cropped to its monitor: the half that lies beyond the screen edge must not show on a neighbouring screen. A
        // drop that is carried or flying is not: it crosses from one screen to the next.
        Present((int)Math.Round(_drop.X) - px / 2, (int)Math.Round(_drop.Y) - px / 2, px, px,
            (g, bits) => Painter.DrawDrop(g, bits, px, scale, shown, _settings.ShowRemaining, look, state, crisp), _splash >= 0 ? _on.Monitor : null);
        if (!crisp) { Native.SetTimer(_hwnd, TimerCrisp, 150, 0); Native.KillTimer(_hwnd, TimerTrim); }
    }

    /// The docked bar is pulled off its edge and becomes a drop under the pointer.
    private void Detach(POINT p)
    {
        _dragging = false; _pressed = false; _float = true; _held = true; _dropMoved = true; _splash = -1;
        _t = 0; _v = 0; _target = 0; _detail = false;
        Native.KillTimer(_hwnd, TimerSpring); Native.KillTimer(_hwnd, TimerHover);
        if (_panel.IsOpen) _panel.Hide();
        _drop.X = p.X; _drop.Y = p.Y; _drop.Vx = _drop.Vy = 0; _pointer = p; _on = _home;
        _dropTick = _clock.ElapsedTicks; Native.SetTimer(_hwnd, TimerDrop, 15, 0);
        RenderDrop();
    }

    private void GrabDrop(POINT p)
    {
        if (_splash >= 0) return;
        _held = true; _dropMoved = false; _downAt = p; _pointer = p; _dropDrawn = (int.MinValue, 0); Native.SetCapture(_hwnd);
        _dropTick = _clock.ElapsedTicks; Native.SetTimer(_hwnd, TimerDrop, 15, 0);
    }

    private void ReleaseDrop()
    {
        if (!_held) return;
        _held = false; Native.ReleaseCapture();
        var scale = Scale; var (on, _, free, open) = Fly(); var bounds = on.Work;      // the monitor it is on, its own edges only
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
            // Let go right next to a free edge: it merges into it without needing a throw. (The only way onto an edge shared with
            // another monitor: a throw goes through.)
            var r = _drop.Radius;
            (_drop.X, _drop.Y) = side switch { Side.Left => (bounds.Left + r, _drop.Y), Side.Right => (bounds.Right - r, _drop.Y), Side.Top => (_drop.X, bounds.Top + r), _ => (_drop.X, bounds.Bottom - r) };
            _drop.Vx = _drop.Vy = 0; _splash = 0; _splashSide = side;
        }
        // Otherwise it keeps the speed it had: a throw.
        _dropTick = _clock.ElapsedTicks; Native.SetTimer(_hwnd, TimerDrop, 15, 0);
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
            // The walls are the work area, so the taskbar is never covered; only sides without a taskbar can be splashed into, and
            // never a side that opens onto another monitor.
            var (_, walls, free, open) = Fly();
            switch (_drop.Step(dt, walls, free & ~open))
            {
                case DropEvent.Splash: _splash = 0; _splashSide = _drop.HitSide; break;
                case DropEvent.Rest: Native.KillTimer(_hwnd, TimerDrop); break;
            }
        }
        RenderDrop();
    }

    /// The splash is over: the drop becomes the bar on that edge, at the place it hit, and swells out once before settling.
    private void Dock(Side side)
    {
        Native.KillTimer(_hwnd, TimerDrop);
        _float = false; _held = false; _splash = -1;
        // The monitor it splashed on becomes the bar's own: saved first, then read back, so everything below is about that monitor.
        var on = Fly().On;
        (_settings.ScreenX, _settings.ScreenY) = on.Primary ? (null, null) : ((int?, int?))Seams.Centre(on.Monitor);
        UpdateBlocked();
        var (work, m) = WorkArea();
        if ((_blocked & side.Flag()) == 0)   // the taskbar may have moved there in the meantime: then the assigned side is left alone
        {
            _settings.Side = side;
            _settings.TopFraction = DockGeometry.AlongFor(side, (int)Math.Round(side.IsVertical() ? _drop.Y : _drop.X), Bx(work), Painter.Canvas(m, 1f, LookFor(side)).Full);
            Save();
        }
        _t = 0; _v = 4f; _target = 0; Kick();
        Render();
    }

    /// Back to the docked bar without choosing a new side (Reset position, Lock to side).
    private void StopFloating()
    {
        if (!_float) return;
        Native.KillTimer(_hwnd, TimerDrop);
        if (_held) Native.ReleaseCapture();
        _float = false; _held = false; _splash = -1; _t = 0; _v = 4f; _target = 0; Kick();
    }

    /// A resting drop must stay reachable: after a screen or taskbar change it is moved back inside the work area.
    private void KeepDropOnScreen()
    {
        if (!_float || _held || _splash >= 0) return;
        var (x, y) = DropPhysics.ClampInto(_drop.X, _drop.Y, _drop.Radius, Fly().On.Work);      // the monitor nearest to where it lies
        if (x == _drop.X && y == _drop.Y) return;
        _drop.X = x; _drop.Y = y; _drop.Vx = _drop.Vy = 0; RenderDrop(crisp: true);
    }

    // ---- settings panel -----------------------------------------------------------------------------------------------

    private void OpenPanel(bool fromTray)
    {
        ShowBeside(fromTray);
        // While the panel is showing, keep the bar open so every change can be seen on it; the hover tick closes it afterwards.
        if (_panel.IsOpen) { _hover.Update(true, DateTimeOffset.Now); SetTarget(OpenTarget); Native.SetTimer(_hwnd, TimerHover, 100, 0); }
    }

    /// Toggle settings beside the bar, or beside the tray if opened from there.
    private void ShowBeside(bool fromTray)
    {
        // On the monitor the bar is on. A loose drop may lie on another monitor than the bar's own: then on that one.
        var screen = _float ? Fly().On : _home;
        var work = new RECT { Left = screen.Work.Left, Top = screen.Work.Top, Right = screen.Work.Right, Bottom = screen.Work.Bottom };
        var dpi = screen.Dpi;
        if (fromTray)
        {
            // by the tray, which is on the main monitor wherever the bar is
            var main = MainScreen(); var mw = new RECT { Left = main.Work.Left, Top = main.Work.Top, Right = main.Work.Right, Bottom = main.Work.Bottom };
            _panel.Toggle(mw.Right - 12, mw.Bottom, mw, main.Dpi); return;
        }
        Native.GetWindowRect(_hwnd, out var r);
        var ps = (dpi == 0 ? 96 : dpi) / 96f;
        var panelW = (int)Math.Ceiling(PanelLayout.Width * ps); var panelH = (int)Math.Ceiling(_panel.HeightUnits() * ps);
        if (_float)
        {
            // beside the drop, on the side of it with more room
            var roomLeft = _drop.X - work.Left > work.Right - _drop.X;
            _panel.Toggle(roomLeft ? r.Left - 6 : r.Right + 6 + panelW, (r.Top + r.Bottom) / 2, work, dpi); return;
        }
        switch (ShownSide)
        {
            case Side.Left: _panel.Toggle(r.Right + 6 + panelW, (r.Top + r.Bottom) / 2, work, dpi); break;
            case Side.Top: _panel.Toggle((r.Left + r.Right + panelW) / 2, r.Bottom + 6 + panelH / 2, work, dpi); break;
            case Side.Bottom: _panel.Toggle((r.Left + r.Right + panelW) / 2, r.Top - 6 - panelH / 2, work, dpi); break;
            default: _panel.Toggle(r.Left - 6, (r.Top + r.Bottom) / 2, work, dpi); break;
        }
    }

    /// A picture over unmanaged pixels, arranged as the window's own (premultiplied ARGB, rows of w * 4 bytes): the painters draw
    /// into it off screen, for the settings preview and the offscreen pictures.
    private readonly struct RawBitmap : IDisposable
    {
        public readonly nint Bits; public readonly Bitmap Bitmap;
        public RawBitmap(int w, int h)
        {
            Bits = Marshal.AllocHGlobal(w * h * 4);
            try { Bitmap = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, Bits); }
            catch { Marshal.FreeHGlobal(Bits); throw; }
        }
        public void Dispose() { Bitmap.Dispose(); Marshal.FreeHGlobal(Bits); }
    }

    /// For the pictures made by --snapshot, --record and --record-throw: USAGEBAR_OUTLINE=RRGGBB draws the bar with that outline; without it, none.
    private static int SnapOutline() =>
        int.TryParse(Environment.GetEnvironmentVariable("USAGEBAR_OUTLINE"), System.Globalization.NumberStyles.HexNumber, null, out var rgb) ? rgb : -1;

    /// Draws the small view of the bar into the settings window's preview box, docked to the same edge as the real bar. Its size follows
    /// the size setting (the largest is as large as fits, and no more than 1.3 times real size in the small box: a taller box allows more in step). Reports where each gauge and its text are, and where the bar's body is
    /// (`bar`), in the box's units, so they can be dragged.
    internal static IReadOnlyList<SmallHit> PaintPreview(Graphics g, Area box, float scale, IReadOnlyList<ProviderUsage> rows, BarSettings st, Side side, out Area bar)
    {
        var look = new Painter.Look(1f, st.MonoColors, false, 1f, side, st.LimitNames, st.ShowNumbers, st.ColorBlindSafe, st.OutlineTint);
        var unit = Painter.Metrics.For(1f, rows, st.LimitNames, st.ShowNumbers, st.TextPlace, st.ShowRemaining, st.ColorBlindSafe);
        var (w1, h1, _) = Painter.Canvas(unit, 0f, look);
        var fit = Math.Min(1.3f * box.H / PanelLayout.PreviewH, Math.Min((box.W - 20) / w1, (box.H - 20) / h1)) * ProviderView.PreviewGrow(st.SizePercent);
        var m = unit with { Scale = scale * fit };
        var (w, h, _) = Painter.Canvas(m, 0f, look);
        var hits = new List<SmallHit>();
        using var picture = new RawBitmap(w, h);
        Painter.Probe = hits;
        try { using var bg = Graphics.FromImage(picture.Bitmap); Painter.Draw(bg, picture.Bits, w, h, m, 0f, 0f, rows, st.ShowRemaining, DateTimeOffset.Now, new Dictionary<string, string>(), look); }
        finally { Painter.Probe = null; }
        float bx = box.X * scale, by = box.Y * scale, bw = box.W * scale, bh = box.H * scale;
        var px = (float)Math.Round(side == Side.Right ? bx + bw - w : side == Side.Left ? bx : bx + (bw - w) / 2);
        var py = (float)Math.Round(side == Side.Top ? by : side == Side.Bottom ? by + bh - h : by + (bh - h) / 2);
        // pixel for pixel; the clip to the box stays. Only a shift is kept (set when just a part of the window is being painted).
        var state = g.Save(); float ox, oy; using (var at = g.Transform) { ox = at.OffsetX; oy = at.OffsetY; }
        g.ResetTransform();
        g.DrawImageUnscaled(picture.Bitmap, (int)Math.Round(px + ox), (int)Math.Round(py + oy));
        g.Restore(state);
        // the body: as deep as the bar is thick, from the edge it is docked to (the picture can be wider than the body)
        var closed = m.At(0f, look); var depth = side.IsVertical() ? closed.FrameAt(0f, false, 1f).W : closed.StripAt(0f, false, 1f).D;
        bar = side switch
        {
            Side.Right => new Area((px + w - depth) / scale, py / scale, depth / scale, h / scale), Side.Left => new Area(px / scale, py / scale, depth / scale, h / scale),
            Side.Top => new Area(px / scale, py / scale, w / scale, depth / scale), _ => new Area(px / scale, (py + h - depth) / scale, w / scale, depth / scale),
        };
        return hits.Select(k => new SmallHit(k.Id, (k.Cx + px) / scale, (k.Cy + py) / scale, k.R / scale,
            k.Text.W <= 0 ? default : new Area((k.Text.X + px) / scale, (k.Text.Y + py) / scale, k.Text.W / scale, k.Text.H / scale))).ToList();
    }

    /// Called by the panel after every change. Sliders apply live; "saved" writes the file once the drag or the panel is done.
    private void ApplySetting(string id)
    {
        _rows = null;      // providers, limits or their order may have changed
        switch (id)
        {
            case "opacity" or "size": Render(); return;
            case "saved" or "tab": Save(); return;
            case "show": TrayUpdate(); Render(); break;
            case "idle": _detail = false; if (_target > 0) SetTarget(OpenTarget); Render(); ApplyAlwaysOpen(); break;
            case "position": if (_settings.LockSide) { StopFloating(); Render(); } break;
            case "interval": ScheduleNext(null); break;
            case "ontop": ApplyTopmost(); break;
            case "forecast": RebuildForecasts(); Render(); break;
            case "fullscreen": Housekeeping(); break;
            case "colors": TrayUpdate(); Render(); break;
            case var _ when id.StartsWith("outline"): Render(); break;      // the line round the body: on, off, or another colour
            case "refresh": StartRefresh(manual: true); return;
            case "update": Native.ShellExecuteW(0, "open", UpdateCheck.PageUrl, null, null, 1); return;
            case "side": StopFloating(); UpdateBlocked(); Render(); break;      // the bar was dragged to another edge in the preview
            case "reset": StopFloating(); _settings.TopFraction = 0.5; _settings.Side = Side.Right; _settings.ScreenX = _settings.ScreenY = null; UpdateBlocked(); Render(); break;      // the main monitor, right edge, middle
            case "exit": Save(); Native.DestroyWindow(_hwnd); return;
            case var _ when id.StartsWith("prov:") || id.StartsWith("limit:") || id.StartsWith("pick:") || id is "under" or "place" or "order": RebuildForecasts(); TrayUpdate(); Render(); break;
        }
        Save();
    }

    private void ApplyTopmost()
    {
        Native.SetWindowPos(_hwnd, _settings.KeepOnTop ? -1 /* HWND_TOPMOST */ : -2 /* HWND_NOTOPMOST */, 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
        PanelsInFront();
    }

    private void ApplyAlwaysOpen()
    {
        if (_settings.AlwaysOpen) { _hover.Update(true, DateTimeOffset.Now); SetTarget(OpenTarget); }
        Native.SetTimer(_hwnd, TimerHover, 100, 0);   // the tick opens or closes the bar to match
    }

    private void Save() => _settings.Save(SettingsPath);

    private static bool IsAutostart() { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("UsageBar") is string; }

    private static void SetAutostart(bool on)
    {
        // The Run key is made if it is missing: a fresh Windows Server 2025 user has none, and "Start at login" silently did nothing there.
        using var k = on ? Registry.CurrentUser.CreateSubKey(RunKey) : Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (on) k?.SetValue("UsageBar", $"\"{Environment.ProcessPath}\""); else k?.DeleteValue("UsageBar", throwOnMissingValue: false);
    }
}
