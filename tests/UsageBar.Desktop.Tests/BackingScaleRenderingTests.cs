using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;
using Xunit;

namespace UsageBar.Desktop.Tests;

// Inject Avalonia's real headless platform's per-window options, not an app-side scale override.
// Its logical desktop mode models macOS: screen coordinates stay points while the backing surface changes DPI.
public sealed class BackingScaleRenderingTests
{
    [AvaloniaTheory]
    [InlineData(Side.Left, 2)]
    [InlineData(Side.Right, 2)]
    [InlineData(Side.Top, 2)]
    [InlineData(Side.Bottom, 2)]
    [InlineData(Side.Right, 1.5)]
    [InlineData(Side.Right, 1)]
    public void Docked_render_uses_backing_pixels_without_moving_screen_geometry(Side side, double backing)
    {
        using var h = new Bar();
        h.Settings.Side = side;
        h.Set("_t", 1f); h.Set("_target", 1f);
        h.Call("Render", true);
        var placed = h.Get<PixelRect>("_placed");
        var width = h.Window.Width; var height = h.Window.Height;
        h.Window.SetRenderScaling(backing);
        h.Call("Render", true);
        Assert.Equal(1, h.Window.Screens.Primary!.Scaling);
        Assert.Equal(backing, h.Window.RenderScaling);
        Assert.Equal(placed, h.Get<PixelRect>("_placed"));
        Assert.Equal(width, h.Window.Width); Assert.Equal(height, h.Window.Height);
        Assert.Equal(new PixelPoint(placed.X + 10, placed.Y + 10), h.Window.PointToScreen(new Point(10, 10)));
        var bitmap = h.Get<WriteableBitmap>("_bitmap");
        Assert.Equal(new PixelSize((int)Math.Ceiling(width * backing), (int)Math.Ceiling(height * backing)), bitmap.PixelSize);
        Assert.Equal(96 * backing, bitmap.Dpi.X);
        Assert.Equal(96 * backing, bitmap.Dpi.Y);
        Assert.True(h.Get<SKBitmap>("_frame").Width > 0);
        Save(h.Window, bitmap, $"bar-{side}-{backing}");
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void Backing_scale_does_not_move_the_bar_action_hit_targets(double backing)
    {
        using var h = new Bar(); h.Set("_t", 1f); h.Set("_target", 1f);
        h.Window.SetRenderScaling(backing); h.Call("Render", true);
        var home = h.Result<object>("HomeScreen");
        var metrics = h.Result<SkiaPainter.Metrics>("MetricsFor", home);
        var look = h.Result<SkiaPainter.Look>("LookFor", h.Settings.Side);
        var (w, height, _) = SkiaPainter.Canvas(metrics, 1, look);
        var placed = h.Get<PixelRect>("_placed");
        var offset = typeof(BarWindow).GetMethod("Offset", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [look.Side, placed.Size, w, height]);
        var at = (PixelPoint)offset!;
        var target = (from y in Enumerable.Range(0, height) from x in Enumerable.Range(0, w)
                      where SkiaPainter.ActionAt(metrics, 1, look, w, height, x, y) == SkiaPainter.BarAction.Refresh
                      select new Point(at.X + x, at.Y + y)).First();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        h.Window.MouseMove(target); h.Window.MouseDown(target, Avalonia.Input.MouseButton.Left);
        Assert.Equal(SkiaPainter.BarAction.Refresh, h.Get<SkiaPainter.BarAction>("_actionDown"));
        h.Call("CancelPointerGesture"); h.Window.MouseUp(target, Avalonia.Input.MouseButton.Left);
    }

    [AvaloniaFact]
    public void Physical_screen_coordinates_at_scale_two_still_present_one_backing_pixel_per_window_pixel()
    {
        using var h = new Bar(coordinateScale: 2);
        h.Window.SetRenderScaling(2); h.Set("_t", 1f); h.Set("_target", 1f); h.Call("Render", true);
        var placed = h.Get<PixelRect>("_placed"); var bitmap = h.Get<WriteableBitmap>("_bitmap");
        Assert.Equal(2, h.Window.Screens.Primary!.Scaling);
        Assert.Equal(placed.Size, bitmap.PixelSize); Assert.Equal(192, bitmap.Dpi.X);
        Assert.Equal(new PixelPoint(placed.X + 20, placed.Y + 20), h.Window.PointToScreen(new Point(10, 10)));
        Save(h.Window, bitmap, "physical-screen-2-backing-2");
    }

    [AvaloniaFact]
    public void Backing_scale_change_repaints_an_idle_bar_without_a_new_reading_or_pointer_event()
    {
        using var h = new Bar(); h.Call("Render", true);
        h.Window.SetRenderScaling(2);
        Assert.Equal(192, h.Get<WriteableBitmap>("_bitmap").Dpi.X);
    }

    [AvaloniaFact]
    public void Backing_scale_change_repaints_open_settings_without_a_pointer_event()
    {
        var settings = new BarSettings().Normalize(); var data = Demo.Data();
        var window = new SettingsWindow(new SettingsModel(settings, () => false, _ => { }, () => data), _ => { },
            (SKCanvas canvas, Area box, float scale, out Area bar) => SkiaPreview.PaintPreview(canvas, box, scale, data, settings, settings.Side, out bar), () => settings.Side);
        try
        {
            LogicalDesktop(window); window.Toggle(1100, 750, new PixelRect(0, 0, 1500, 1500), 1);
            var position = window.Position; var width = window.Width;
            window.SetRenderScaling(2);
            Assert.Equal(192, Field<WriteableBitmap>(window, "_bitmap").Dpi.X);
            Assert.Equal(position, window.Position); Assert.Equal(width, window.Width);
        }
        finally { window.Destroy(); }
    }

    [AvaloniaTheory]
    [InlineData(2)]
    [InlineData(1.5)]
    [InlineData(1)]
    public void Settings_render_and_partial_repaint_use_backing_pixels_not_screen_scale(double backing)
    {
        var settings = new BarSettings().Normalize();
        var data = Demo.Data();
        var model = new SettingsModel(settings, () => false, _ => throw new InvalidOperationException("no OS autostart"), () => data);
        var previewScales = new List<float>();
        var window = new SettingsWindow(model, _ => { }, (SKCanvas canvas, Area box, float scale, out Area bar) =>
        {
            previewScales.Add(scale);
            return SkiaPreview.PaintPreview(canvas, box, scale, data, settings, settings.Side, out bar);
        }, () => settings.Side);
        try
        {
            LogicalDesktop(window);
            window.SetRenderScaling(backing);
            window.Toggle(1100, 750, new PixelRect(0, 0, 1500, 1500), 1);
            var bitmap = Field<WriteableBitmap>(window, "_bitmap");
            Assert.Equal(96 * backing, bitmap.Dpi.X);
            Assert.Equal(new PixelSize((int)Math.Ceiling(window.Width * backing), (int)Math.Ceiling(window.Height * backing)), bitmap.PixelSize);
            Assert.Contains((float)(backing * 3), previewScales); // the real panel painter supersamples 3x
            var controls = Field<IReadOnlyList<UsageBar.Core.Control>>(window, "_controls");
            var opacity = controls.Single(c => c.Id == "opacity").Track;
            var point = new Point(opacity.X + .3 * opacity.W, opacity.Y + opacity.H / 2);
            window.MouseMove(point); window.MouseDown(point, Avalonia.Input.MouseButton.Left); window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Assert.Equal(30, settings.OpacityPercent); // actual pointer routing must remain in design/screen units
            Assert.Same(bitmap, Field<WriteableBitmap>(window, "_bitmap"));
            Save(window, bitmap, $"settings-{backing}");
        }
        finally { window.Destroy(); }
    }

    [AvaloniaTheory]
    [InlineData(Side.Left)]
    [InlineData(Side.Right)]
    [InlineData(Side.Top)]
    [InlineData(Side.Bottom)]
    public void Drop_render_keeps_physics_and_crop_in_screen_units_at_Retina_backing(Side wall)
    {
        using var h = new Bar();
        var screen = h.Window.Screens.Primary!;
        var drop = h.Get<DropPhysics>("_drop");
        drop.X = screen.Bounds.X + screen.Bounds.Width / 2;
        drop.Y = screen.Bounds.Y + screen.Bounds.Height / 2;
        if (wall == Side.Left) drop.X = screen.Bounds.X;
        if (wall == Side.Right) drop.X = screen.Bounds.Right;
        if (wall == Side.Top) drop.Y = screen.Bounds.Y;
        if (wall == Side.Bottom) drop.Y = screen.Bounds.Bottom;
        h.Set("_float", true); h.Set("_splash", .4f); h.Set("_splashSide", wall);
        h.Call("RenderDrop", true);
        var placed = h.Get<PixelRect>("_placed"); var radius = drop.Radius;
        h.Window.SetRenderScaling(2);
        h.Call("RenderDrop", true);
        Assert.Equal(placed, h.Get<PixelRect>("_placed"));
        Assert.Equal(radius, drop.Radius);
        var bitmap = h.Get<WriteableBitmap>("_bitmap");
        Assert.Equal(new PixelSize(placed.Width * 2, placed.Height * 2), bitmap.PixelSize);
        Assert.Equal(192, bitmap.Dpi.X);
        Assert.Equal(bitmap.PixelSize.Width, h.Get<SKBitmap>("_frame").Width);
        // The monitor edge is inside the drop's backing bitmap. Beyond it every pixel must be transparent.
        using var image = SKBitmap.Decode(Encode(bitmap));
        var nonempty = 0;
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
            {
                var a = image.GetPixel(x, y).Alpha;
                var sx = placed.X + x / 2.0; var sy = placed.Y + y / 2.0;
                if (sx < screen.Bounds.X || sx >= screen.Bounds.Right || sy < screen.Bounds.Y || sy >= screen.Bounds.Bottom) Assert.Equal(0, a);
                else if (a != 0) nonempty++;
            }
        Assert.True(nonempty > 100);
        Save(h.Window, bitmap, $"drop-{wall}-2");
    }

    private static byte[] Encode(Bitmap bitmap)
    {
        using var stream = new MemoryStream(); bitmap.Save(stream, PngBitmapEncoderOptions.Default); return stream.ToArray();
    }

    internal static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    internal static void Save(Window window, WriteableBitmap bitmap, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.Equal(bitmap.PixelSize, frame.PixelSize);
        using var expected = SKBitmap.Decode(Encode(bitmap));
        using var presented = SKBitmap.Decode(Encode(frame));
        var differing = 0;
        for (var y = 0; y < expected.Height; y++)
            for (var x = 0; x < expected.Width; x++)
            {
                var a = expected.GetPixel(x, y); var b = presented.GetPixel(x, y);
                // Headless capture is RGB, composited on black; compare premultiplied colour, not source alpha.
                if (Math.Abs(a.Red * a.Alpha / 255 - b.Red * b.Alpha / 255) > 2 ||
                    Math.Abs(a.Green * a.Alpha / 255 - b.Green * b.Alpha / 255) > 2 ||
                    Math.Abs(a.Blue * a.Alpha / 255 - b.Blue * b.Alpha / 255) > 2) differing++;
            }
        Assert.True(differing < expected.Width * expected.Height / 1000 + 1, $"{name}: {differing} pixels differ between backing picture and actual composed window");
        var dir = Environment.GetEnvironmentVariable("USAGEBAR_RENDER_EVIDENCE");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        bitmap.Save(Path.Combine(dir, name + "-picture.png"), PngBitmapEncoderOptions.Default);
        frame.Save(Path.Combine(dir, name + "-window.png"), PngBitmapEncoderOptions.Default);
    }

    internal static void LogicalDesktop(Window window, double coordinateScale = 1)
    {
        var impl = typeof(Window).GetProperty("PlatformImpl", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)!.GetValue(window)!;
        var options = impl.GetType().GetField("_options", BindingFlags.NonPublic | BindingFlags.Instance)!;
        // Replace, don't mutate the options shared by all headless windows/tests.
        options.SetValue(impl, new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false, UseLogicalDesktopCoordinates = coordinateScale == 1 });
        typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(window.Screens.Primary!, coordinateScale);
    }

    internal sealed class Bar : IDisposable
    {
        internal readonly BarWindow Window;
        internal readonly BarSettings Settings;
        private readonly string _dir;
        private readonly string? _previous;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        internal Bar(double coordinateScale = 1)
        {
            _previous = Environment.GetEnvironmentVariable("USAGEBAR_DIR");
            Assert.False(string.IsNullOrWhiteSpace(_previous));
            _dir = Directory.CreateDirectory(Path.Combine(_previous!, "backing-" + Guid.NewGuid().ToString("N"))).FullName;
            Environment.SetEnvironmentVariable("USAGEBAR_DIR", _dir);
            var settings = new BarSettings().Normalize();
            settings.HideInFullscreen = false;
            settings.Save(AppPaths.SettingsPath);
            Window = new BarWindow(demo: true, plain: false, new ClassicDesktopStyleApplicationLifetime());
            LogicalDesktop(Window, coordinateScale);
            Settings = Get<BarSettings>("_settings");
            Window.Show();
        }
        internal T Get<T>(string name) => (T)typeof(BarWindow).GetField(name, Private)!.GetValue(Window)!;
        internal void Set(string name, object? value) => typeof(BarWindow).GetField(name, Private)!.SetValue(Window, value);
        internal T Result<T>(string name, params object?[] args) => (T)typeof(BarWindow).GetMethod(name, Private)!.Invoke(Window, args)!;
        internal void Call(string name, params object?[] args) => typeof(BarWindow).GetMethod(name, Private)!.Invoke(Window, args);
        public void Dispose()
        {
            Call("CloseFeeds");
            Get<DispatcherTimer?>("_dropTimer")?.Stop();
            foreach (var name in new[] { "_houseTimer", "_hoverTimer", "_crispTimer", "_restTimer" }) Get<DispatcherTimer>(name).Stop();
            Get<SettingsWindow?>("_panel")?.Destroy();
            Set("_quitting", true); Window.Close();
            Get<SKBitmap?>("_frame")?.Dispose(); Get<WriteableBitmap?>("_bitmap")?.Dispose();
            Environment.SetEnvironmentVariable("USAGEBAR_DIR", _previous);
            Directory.Delete(_dir, true);
        }
    }
}
