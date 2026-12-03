using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using UsageBar.Core;
using Xunit;

namespace UsageBar.Desktop.Tests;

// Real headless Avalonia bar and drop state; no native input/tray, network feeds or user settings.
public sealed class DropInteractionTests
{
    [AvaloniaFact]
    public void Dock_restores_always_open_after_detaching_away_from_the_pointer()
    {
        using var h = new Harness();
        h.Settings.AlwaysOpen = true;
        h.Call("ApplyAlwaysOpen");
        Assert.Equal(1f, h.Get<float>("_target"));
        h.Call("Detach", new PixelPoint(400, 400));
        Assert.False(h.Get<DispatcherTimer>("_hoverTimer").IsEnabled);
        var drop = h.Get<DropPhysics>("_drop");
        drop.X = 500; drop.Y = 500;
        h.Call("Dock", Side.Right);
        Assert.False(h.Get<bool>("_float"));
        Assert.Equal(1f, h.Get<float>("_target"));
        Assert.True(h.Get<DispatcherTimer>("_hoverTimer").IsEnabled);
    }

    [AvaloniaFact]
    public void Resetting_a_floating_drop_restores_always_open()
    {
        using var h = new Harness();
        h.Settings.AlwaysOpen = true;
        h.Call("Detach", new PixelPoint(400, 400));
        h.Call("StopFloating");
        Assert.False(h.Get<bool>("_float"));
        Assert.Equal(1f, h.Get<float>("_target"));
        Assert.True(h.Get<DispatcherTimer>("_hoverTimer").IsEnabled);
    }

    [AvaloniaTheory]
    [InlineData(Side.Left)]
    [InlineData(Side.Right)]
    [InlineData(Side.Top)]
    [InlineData(Side.Bottom)]
    public void Resetting_to_the_docked_bar_keeps_its_original_edge_fraction_and_expanded_rectangle(Side side)
    {
        using var h = new Harness();
        h.Settings.Side = side;
        h.Settings.TopFraction = .27;
        h.Settings.AlwaysOpen = true;
        h.Settings.MotionSpeed = 2;
        h.Call("ApplyAlwaysOpen"); h.Call("Step");
        var original = h.Get<PixelRect>("_placed");
        Assert.Equal(1f, h.Get<float>("_t"));
        h.Call("Detach", new PixelPoint(400, 400));
        h.Call("StopFloating"); h.Call("Step");
        Assert.Equal(side, h.Settings.Side);
        Assert.Equal(.27, h.Settings.TopFraction);
        Assert.Equal(1f, h.Get<float>("_t"));
        Assert.Equal(original, h.Get<PixelRect>("_placed"));
    }

    [AvaloniaFact]
    public void Always_open_overrides_slim_click_details_and_settles_fully_expanded()
    {
        using var h = new Harness();
        h.Settings.SlimIdle = h.Settings.DetailsOnClick = h.Settings.AlwaysOpen = true;
        h.Settings.MotionSpeed = 2;
        h.Call("ApplyAlwaysOpen");
        Assert.Equal(1f, h.Get<float>("_target"));
        h.Call("Step");
        Assert.Equal(1f, h.Get<float>("_t"));
        Assert.False(h.Get<bool>("_detail"));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Returning_from_a_drop_preserves_an_open_settings_panel(bool dock)
    {
        using var h = new Harness();
        h.Call("Detach", new PixelPoint(400, 400));
        h.Call("OpenPanel", false);
        Assert.True(h.Get<SettingsWindow>("_panel").IsOpen);
        if (dock) h.Call("Dock", Side.Right); else h.Call("StopFloating");
        Assert.True(h.Get<SettingsWindow>("_panel").IsOpen);
        Assert.Equal(1f, h.Get<float>("_target"));
        Assert.True(h.Get<DispatcherTimer>("_hoverTimer").IsEnabled);
    }

    [AvaloniaFact]
    public void This_screen_clamps_the_initial_detached_drop_before_selecting_a_neighbour()
    {
        using var h = new Harness();
        h.Settings.StayOnScreen = true;
        h.Settings.Side = Side.Top;
        h.Settings.TopFraction = 1;
        // Diagonal inward pull from the top-right corner crosses the seam before Detach runs.
        var pointer = new PixelPoint(1250, 160);
        h.Call("Detach", pointer);
        var drop = h.Get<DropPhysics>("_drop");
        Assert.Equal(1200 - drop.Radius, drop.X);
        Assert.Equal(pointer.Y, drop.Y);
        var fly = h.FlyHome();
        Assert.Equal(h.Monitors.AllScreens[0].Bounds, fly);
        h.AdvanceDrop();
        Assert.Equal(h.Monitors.AllScreens[0].Bounds, h.FlyHome());
        Assert.Equal(1200 - drop.Radius, drop.X);
    }

    [AvaloniaTheory]
    [InlineData(0, 0, -50, 160, 55)]
    [InlineData(0, 0, 160, -50, 130)]
    [InlineData(-1800, -1100, 1250, 160, 130)]
    [InlineData(-1800, -1100, 160, 950, 55)]
    public void This_screen_uses_the_saved_home_work_area_and_current_drop_radius(int x, int y, int px, int py, int size)
    {
        using var h = new Harness();
        var template = h.Monitors.AllScreens[0];
        var bounds = new PixelRect(x, y, 1200, 900);
        var work = new PixelRect(x + 20, y + 30, 1140, 840);
        h.Monitors.Replace(TestScreen(template, new(3000, 3000, 1200, 900), new(3000, 3000, 1200, 900), true),
            TestScreen(template, bounds, work),
            TestScreen(template, new(x - 1200, y, 1200, 900), new(x - 1200, y, 1200, 900)),
            TestScreen(template, new(x + 1200, y, 1200, 900), new(x + 1200, y, 1200, 900)),
            TestScreen(template, new(x, y - 900, 1200, 900), new(x, y - 900, 1200, 900)),
            TestScreen(template, new(x, y + 900, 1200, 900), new(x, y + 900, 1200, 900)));
        h.Settings.ScreenX = x + 600; h.Settings.ScreenY = y + 450;
        h.Settings.StayOnScreen = true;
        h.Settings.SizePercent = size;
        var pointer = new PixelPoint(x + px, y + py);
        h.Call("Detach", pointer);
        Assert.Equal(pointer, h.Get<PixelPoint>("_pointer"));
        var drop = h.Get<DropPhysics>("_drop");
        for (var step = 0; step < 4; step++)
        {
            Assert.Equal(bounds, h.FlyHome());
            Assert.InRange(drop.X, work.X + drop.Radius, work.Right - drop.Radius);
            Assert.InRange(drop.Y, work.Y + drop.Radius, work.Bottom - drop.Radius);
            h.AdvanceDrop();
        }
    }

    [AvaloniaFact]
    public void Free_position_can_still_detach_directly_onto_an_adjacent_monitor()
    {
        using var h = new Harness();
        h.Settings.StayOnScreen = false;
        var pointer = new PixelPoint(1250, 160);
        h.Call("Detach", pointer);
        var drop = h.Get<DropPhysics>("_drop");
        Assert.Equal(pointer.X, drop.X);
        Assert.Equal(pointer.Y, drop.Y);
        Assert.Equal(h.Monitors.AllScreens[1].Bounds, h.FlyHome());
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Returning_to_normal_idle_restarts_hover_and_can_close_after_the_grace_period(bool dock)
    {
        using var h = new Harness();
        h.Call("Detach", new PixelPoint(400, 400));
        if (dock) h.Call("Dock", Side.Right); else h.Call("StopFloating");
        Assert.True(h.Get<DispatcherTimer>("_hoverTimer").IsEnabled);
        Assert.Equal(0f, h.Get<float>("_target"));
        h.Get<HoverTracker>("_hover").Update(false, DateTimeOffset.Now - TimeSpan.FromSeconds(1));
        h.Call("OnHoverTick");
        Assert.False(h.Get<DispatcherTimer>("_hoverTimer").IsEnabled);
        Assert.Equal(0f, h.Get<float>("_target"));
    }

    [AvaloniaFact]
    public void A_screen_change_hides_the_panel_and_reopening_captures_the_remaining_work_area()
    {
        using var h = new Harness();
        h.Settings.ScreenX = 1800; h.Settings.ScreenY = 450;
        h.Window.Start(); // exercise the real Screens.Changed subscription, not a test-only handler
        h.Call("OpenPanel", false);
        var panel = h.Get<SettingsWindow>("_panel");
        Assert.True(panel.IsOpen);
        var remaining = h.Monitors.AllScreens[0];
        h.Monitors.Replace(remaining);
        Assert.False(panel.IsOpen);
        h.Call("OpenPanel", false);
        Assert.True(panel.IsOpen);
        var work = remaining.WorkingArea;
        Assert.InRange(panel.Position.X, work.X, work.Right - (int)Math.Ceiling(panel.Width));
        Assert.InRange(panel.Position.Y, work.Y, work.Bottom - (int)Math.Ceiling(panel.Height));
        // A normal refresh/relayout must not pull it back into the removed screen's rectangle.
        panel.RefreshReadings();
        Assert.InRange(panel.Position.X, work.X, work.Right - (int)Math.Ceiling(panel.Width));
    }

    internal static Avalonia.Platform.Screen TestScreen(Avalonia.Platform.Screen template, PixelRect bounds, PixelRect work, bool primary = false)
    {
        var screen = (Avalonia.Platform.Screen)typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(template, null)!;
        foreach (var (name, value) in new (string, object)[] { ("Bounds", bounds), ("WorkingArea", work), ("IsPrimary", primary), ("Scaling", 1d) })
            typeof(Avalonia.Platform.Screen).GetProperty(name)!.SetValue(screen, value);
        return screen;
    }

    public class ScreenSet : DispatchProxy
    {
        public IReadOnlyList<Avalonia.Platform.Screen> AllScreens { get; private set; } = [];
        private Action? _changed;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_ScreenCount" => AllScreens.Count,
            "get_AllScreens" => AllScreens,
            "get_Changed" => _changed,
            "set_Changed" => SetChanged((Action?)args![0]),
            "ScreenFromPoint" => AllScreens.FirstOrDefault(s => s.Bounds.Contains((PixelPoint)args![0]!)),
            "ScreenFromRect" => AllScreens.FirstOrDefault(s => s.Bounds.Intersects((PixelRect)args![0]!)),
            "ScreenFromWindow" or "ScreenFromTopLevel" => AllScreens.FirstOrDefault(),
            "RequestScreenDetails" => Task.FromResult(true),
            _ => throw new NotSupportedException(method.Name),
        };
        private object? SetChanged(Action? callback) { _changed = callback; return null; }
        internal void Replace(params Avalonia.Platform.Screen[] screens) { AllScreens = screens; _changed?.Invoke(); }
    }

    internal sealed class Harness : IDisposable
    {
        internal readonly BarWindow Window;
        internal readonly BarSettings Settings;
        internal readonly ScreenSet Monitors;
        private readonly string _dir;
        private readonly string? _previous;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        internal Harness()
        {
            _previous = Environment.GetEnvironmentVariable("USAGEBAR_DIR");
            Assert.False(string.IsNullOrWhiteSpace(_previous));
            _dir = Directory.CreateDirectory(Path.Combine(_previous!, "interaction-" + Guid.NewGuid().ToString("N"))).FullName;
            Environment.SetEnvironmentVariable("USAGEBAR_DIR", _dir);
            var settings = new BarSettings().Normalize();
            settings.HideInFullscreen = false;
            settings.Save(AppPaths.SettingsPath);
            Window = new BarWindow(demo: true, plain: false, new ClassicDesktopStyleApplicationLifetime());
            Settings = Get<BarSettings>("_settings");
            // Avalonia intentionally hides implementation members in its reference assembly; the runtime proxy
            // supplies synthetic monitors without replacing window/input/rendering implementations.
            var screens = DispatchProxy.Create<Avalonia.Platform.IScreenImpl, ScreenSet>();
            Monitors = (ScreenSet)(object)screens;
            var template = Window.Screens.Primary!;
            Monitors.Replace(TestScreen(template, new(0, 0, 1200, 900), new(0, 20, 1200, 840), true),
                TestScreen(template, new(1200, 0, 1200, 900), new(1200, 0, 1200, 900)));
            typeof(TopLevel).GetField("_screens", Private)!.SetValue(Window,
                Activator.CreateInstance(typeof(Screens), Private | BindingFlags.Public, null, [screens], null));
            // Drive spring steps explicitly, never leave an animation callback using disposed test bitmaps.
            Set("_frameRequested", true);
            Window.Show();
            Call("Render", true);
        }

        internal T Get<T>(string name) => (T)typeof(BarWindow).GetField(name, Private)!.GetValue(Window)!;
        internal void Set(string name, object? value) => typeof(BarWindow).GetField(name, Private)!.SetValue(Window, value);
        internal void Call(string name, params object?[] args) => typeof(BarWindow).GetMethod(name, Private)!.Invoke(Window, args);

        internal PixelRect FlyHome()
        {
            var fly = typeof(BarWindow).GetMethod("Fly", Private)!.Invoke(Window, null)!;
            var home = fly.GetType().GetField("Item1")!.GetValue(fly)!;
            return (PixelRect)home.GetType().GetProperty("Bounds")!.GetValue(home)!;
        }
        internal void AdvanceDrop()
        {
            Set("_dropTick", Get<System.Diagnostics.Stopwatch>("_clock").ElapsedTicks - System.Diagnostics.Stopwatch.Frequency / 30);
            Call("DropTick");
        }

        public void Dispose()
        {
            Call("CloseFeeds");
            Get<FullscreenMonitor?>("_fullscreenMonitor")?.Dispose();
            Get<DispatcherTimer?>("_dropTimer")?.Stop();
            foreach (var name in new[] { "_houseTimer", "_hoverTimer", "_crispTimer", "_restTimer" }) Get<DispatcherTimer>(name).Stop();
            Get<SettingsWindow?>("_panel")?.Destroy();
            Get<Avalonia.Controls.TrayIcon?>("_tray")?.Dispose();
            Set("_quitting", true);
            Window.Close();
            Get<SkiaSharp.SKBitmap?>("_frame")?.Dispose();
            Get<Avalonia.Media.Imaging.WriteableBitmap?>("_bitmap")?.Dispose();
            Environment.SetEnvironmentVariable("USAGEBAR_DIR", _previous);
            Directory.Delete(_dir, true);
        }
    }
}
