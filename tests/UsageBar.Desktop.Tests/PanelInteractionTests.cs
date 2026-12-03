using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(UsageBar.Desktop.Tests.PanelTestApplication))]

namespace UsageBar.Desktop.Tests;

public sealed class PanelTestApplication : Application
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<PanelTestApplication>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    public override void Initialize() => Styles.Add(new FluentTheme());
}

// Real window, real painter and pointer routing; fake readings, autostart and change callbacks only.
public sealed class PanelInteractionTests
{
    private sealed class Panel : IDisposable
    {
        internal readonly BarSettings Settings = new BarSettings().Normalize();
        internal readonly List<string> Changes = [];
        internal readonly SettingsModel Model;
        internal readonly SettingsWindow Window;
        internal IReadOnlyList<SmallHit> Hits = [];
        internal Area Bar;
        private static readonly PixelRect Work = new(0, 0, 1500, 1500);
        internal Panel()
        {
            var data = Demo.Data("limits");
            Model = new(Settings, () => false, _ => throw new InvalidOperationException("real autostart not part of test"), () => data);
            Window = new(Model, Changes.Add, (SKCanvas g, Area box, float k, out Area b) =>
            {
                Hits = SkiaPreview.PaintPreview(g, box, k, ProviderView.Select(data, Settings.Providers), Settings, Settings.Side, out b);
                Bar = b; return Hits;
            }, () => Settings.Side);
            Window.Toggle(1100, 750, Work, 1);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        internal Point At(string id, double fraction = 0.5)
        {
            var p = Model.Providers();
            var h = PanelLayout.PreviewFor(Work.Height, Math.Max(PanelLayout.Build(p, tab: 0).Height, PanelLayout.Build(p, tab: 1).Height));
            var c = PanelLayout.Build(p, tab: Model.Tab, side: Settings.Side, previewH: h).Controls.Single(c => c.Id == id);
            var a = c.Kind is ControlKind.Tiles or ControlKind.Segmented or ControlKind.Slider ? c.Track : c.Bounds;
            return new(a.X + fraction * a.W, a.Y + a.H / 2);
        }
        internal void Click(Point p) { Window.MouseMove(p); Window.MouseDown(p, MouseButton.Left); Window.MouseUp(p, MouseButton.Left); }
        public void Dispose() => Window.Destroy();
    }

    [AvaloniaFact]
    public void Both_tabs_and_the_live_preview_change_the_settings()
    {
        using var p = new Panel();
        using var frame = p.Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.True(frame.PixelSize.Width >= PanelLayout.Width);
        p.Click(p.At("opacity", .3)); Assert.Equal(30, p.Settings.OpacityPercent);
        p.Click(p.At("colors", .5)); Assert.True(p.Settings.ColorBlindSafe);
        var (sx, sy) = ProviderView.HandleAt(p.Bar, Side.Right);
        p.Window.MouseMove(new(sx, sy)); p.Window.MouseDown(new(sx, sy), MouseButton.Left);
        p.Window.MouseMove(new(sx - 55, sy)); p.Window.MouseUp(new(sx - 55, sy), MouseButton.Left);
        Assert.True(p.Settings.SizePercent > 85);
        p.Click(p.At("tab", .75)); Assert.Equal(1, p.Model.Tab);
        p.Click(p.At("position", .9)); Assert.True(p.Settings.LockPosition);
        p.Click(p.At("forecast")); Assert.False(p.Settings.ShowForecast);
        p.Click(p.At("fullscreen")); Assert.False(p.Settings.HideInFullscreen);
        p.Click(p.At("speed", .9)); Assert.Equal(2, p.Settings.MotionSpeed);
        Assert.Contains("size", p.Changes); Assert.Contains("saved", p.Changes);
    }

    [AvaloniaFact]
    public void Reorder_move_text_remove_restore_and_drag_the_preview_bar()
    {
        using var p = new Panel();
        void Drag(Point from, Point to) { p.Window.MouseMove(from); p.Window.MouseDown(from, MouseButton.Left); p.Window.MouseMove(to); p.Window.MouseUp(to, MouseButton.Left); }
        var a = p.Hits.Single(h => h.Id == "claude"); var b = p.Hits.Single(h => h.Id == "codex");
        Drag(new(a.Cx, a.Cy), new(b.Cx, b.Cy));
        Assert.Equal(["codex", "claude"], p.Settings.Providers.Select(v => v.Id));
        a = p.Hits.Single(h => h.Id == "claude");
        Drag(new(a.Text.X + a.Text.W / 2, a.Text.Y + a.Text.H / 2), new(a.Cx - a.R * 2, a.Cy));
        Assert.Equal(TextPlace.Left, p.Settings.TextPlace);
        a = p.Hits.Single(h => h.Id == "claude"); var (x, y) = ProviderView.BadgeAt(a, p.Settings.TextPlace);
        p.Click(new(x, y)); Assert.DoesNotContain(p.Hits, v => v.Id == "claude");
        p.Click(p.At("prov:claude")); Assert.Contains(p.Hits, v => v.Id == "claude");
        var background = (from j in Enumerable.Range((int)p.Bar.Y + 2, (int)p.Bar.H - 4)
                          from i in Enumerable.Range((int)p.Bar.X + 2, (int)p.Bar.W - 4)
                          where ProviderView.HitAt(p.Hits, p.Bar, p.Settings.Side, i, j, p.Settings.TextPlace)?.Kind == "bar"
                          select new Point(i, j)).First();
        var preview = p.At("preview"); Drag(background, new(PanelLayout.Pad + 2, preview.Y));
        Assert.Equal(Side.Left, p.Settings.Side);
    }

    [AvaloniaFact]
    public void The_slider_changes_live_and_commits_once_on_release()
    {
        using var p = new Panel(); var a = p.At("opacity", .2); var b = p.At("opacity", .8);
        p.Window.MouseMove(a); p.Window.MouseDown(a, MouseButton.Left); p.Window.MouseMove(b);
        Assert.Equal(80, p.Settings.OpacityPercent); Assert.DoesNotContain("saved", p.Changes);
        p.Window.MouseUp(b, MouseButton.Left); Assert.Single(p.Changes, change => change == "saved");
    }

    [AvaloniaFact]
    public void A_cancelled_ring_press_must_not_open_the_color_picker()
    {
        using var p = new Panel();
        var ring = p.Hits.Single(h => h.Id == "claude"); var at = new Point(ring.Cx, ring.Cy);
        IPointer? pointer = null;
        p.Window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel);
        var initialHeight = p.Window.Height;
        p.Window.MouseMove(at); p.Window.MouseDown(at, MouseButton.Left);
        Assert.NotNull(pointer?.Captured); pointer!.Capture(null); // OS interruption, not a click
        Assert.Equal(initialHeight, p.Window.Height);
        p.Window.MouseUp(at, MouseButton.Left);
        p.Click(at); Assert.True(p.Window.Height > initialHeight, "a real release over the ring opens its color row");
    }
}
