using Avalonia.Threading;

namespace UsageBar.Desktop;

internal sealed partial class BarWindow
{
    private FullscreenMonitor? _fullscreenMonitor;

    /// UI thread only. Call from Housekeeping and after visibility/fullscreen settings or screens change.
    /// Native work is single-flight on a background worker; this method never waits for the native window system.
    private void UpdateFullscreen()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_closed || _quitting || _closing.IsCancellationRequested) { _fullscreenMonitor?.Dispose(); return; }
        if (_fullscreenMonitor is null)
        {
            _fullscreenMonitor = new FullscreenMonitor(CaptureFullscreenContext,
                static (monitor, scale) => FullscreenProbe.AppInFront(monitor, Environment.ProcessId, scale),
                callback => Dispatcher.UIThread.Post(() => Guard("fullscreen", callback), DispatcherPriority.Background),
                ApplyFullscreenVisibility, supported: OperatingSystem.IsMacOS() || OperatingSystem.IsLinux(), closing: _closing.Token);
            Closed += (_, _) => _fullscreenMonitor?.Dispose();
        }
        _fullscreenMonitor.Update();
    }

    private FullscreenContext CaptureFullscreenContext()
    {
        Dispatcher.UIThread.VerifyAccess();
        var context = new FullscreenContext(_closed || _quitting || _closing.IsCancellationRequested,
            _settings.HideInFullscreen, _plain, _settings.BarVisible, IsVisible, _fullscreenHidden, default, Floating: _float);
        // A hidden-by-user/not-yet-shown, plain, disabled or closing window does not even ask for a monitor.
        // An auto-hidden bar DOES continue checking, otherwise it could never reappear.
        if (context.Closing || !context.Enabled || context.Plain || !context.BarVisible || !(context.IsVisible || context.AutoHidden)) return context;
        var home = _float ? Fly().On : HomeScreen();
        // Avalonia.Native 12.2.0 screen bounds are already Quartz points (Scaling=1); X11 uses root pixels.
        // Do not use the drop's saved home screen or rescale mixed-DPI virtual-desktop origins.
        return context with { Monitor = Bx(home.Bounds) };
    }

    private void ApplyFullscreenVisibility(bool hide)
    {
        Dispatcher.UIThread.VerifyAccess();
        var change = FullscreenMonitor.Visibility(hide && !_plain && _settings.HideInFullscreen, _fullscreenHidden,
            _settings.BarVisible, _closed || _quitting || _closing.IsCancellationRequested);
        _fullscreenHidden = change.AutoHidden;    // field is owned by BarWindow.Feeds.cs; never change BarVisible here
        if (change.HideWindow) Hide();
        else if (change.ShowWindow) { Show(); Render(crisp: true); }
    }
}
