using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;
using Xunit;

namespace UsageBar.Desktop.Tests;

public sealed class ShutdownClosingTests
{
    [AvaloniaTheory]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OSShutdown)]
    public void Shutdown_closes_the_bar_and_stops_its_resources_without_recursive_lifetime_shutdown(WindowCloseReason reason)
    {
        using var h = new BackingScaleRenderingTests.Bar();
        h.Call("Render", true);
        var closed = 0; var exits = 0;
        h.Window.Closed += (_, _) => closed++;
        h.Get<IClassicDesktopStyleApplicationLifetime>("_life").Exit += (_, _) => exits++;
        h.Get<DispatcherTimer>("_houseTimer").Start();
        Close(h.Window, reason);
        Assert.Equal(1, closed);
        Assert.True(h.Get<bool>("_quitting")); Assert.True(h.Get<bool>("_closed"));
        Assert.False(h.Get<DispatcherTimer>("_houseTimer").IsEnabled);
        Assert.True(h.Settings.BarVisible); // quitting is not a persisted user request to hide the bar
        Assert.Equal(0, exits);
        h.Call("Cleanup"); // a second cleanup must be harmless and must not request Shutdown
        Assert.Equal(0, exits);
    }

    [AvaloniaTheory]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OSShutdown)]
    public void Shutdown_closes_settings_instead_of_cancelling_and_only_hiding_them(WindowCloseReason reason)
    {
        var settings = new BarSettings().Normalize(); var data = Demo.Data();
        var window = new SettingsWindow(new SettingsModel(settings, () => false, _ => { }, () => data), _ => { },
            (SKCanvas canvas, Area box, float scale, out Area bar) => SkiaPreview.PaintPreview(canvas, box, scale, data, settings, settings.Side, out bar), () => settings.Side);
        try
        {
            window.Toggle(1100, 750, new PixelRect(0, 0, 1500, 1500), 1);
            var closed = 0; window.Closed += (_, _) => closed++;
            Close(window, reason);
            Assert.Equal(1, closed);
            Assert.False(window.IsVisible);
            Assert.Null(BackingScaleRenderingTests.Field<SKBitmap?>(window, "_frame"));
            Assert.False(BackingScaleRenderingTests.Field<DispatcherTimer>(window, "_tidy").IsEnabled);
        }
        finally { window.Destroy(); }
    }

    [AvaloniaFact]
    public void Ordinary_window_close_still_only_hides_the_bar()
    {
        using var h = new BackingScaleRenderingTests.Bar();
        var closed = 0; h.Window.Closed += (_, _) => closed++;
        Close(h.Window, WindowCloseReason.WindowClosing);
        Assert.Equal(0, closed); Assert.False(h.Window.IsVisible); Assert.False(h.Settings.BarVisible);
        Assert.False(h.Get<bool>("_quitting"));
    }

    private static void Close(Window window, WindowCloseReason reason) => typeof(Window)
        .GetMethod("CloseCore", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [reason, false, false]);
}
