using Avalonia;
using Avalonia.Threading;
using UsageBar.Core;
using UsageBar.Desktop.Painting;

namespace UsageBar.Desktop;

/// The settings window and what its changes do to the bar: the same panel and the same reactions as on Windows (BarWindow.cs there,
/// ApplySetting).
internal sealed partial class BarWindow
{
    private SettingsWindow? _panel;
    private SettingsModel? _model;

    private SettingsModel Model => _model ??= new SettingsModel(_settings, () => !_demo && Autostart.IsOn(), on => { if (!_demo) Autostart.Set(on); }, () => _usage);

    private SettingsWindow Panel()
    {
        if (_panel is not null) return _panel;
        PreviewPainter preview = (SkiaSharp.SKCanvas g, Area box, float k, out Area bar) =>
            SkiaPreview.PaintPreview(g, box, k, ProviderView.Select(_demo ? _usage : _usage.Select(u => u.AsOf(DateTimeOffset.Now)).ToList(), _settings.Providers), _settings, ShownSide(HomeScreen()), out bar);
        _panel = new SettingsWindow(Model, id => Guard("setting " + id, () => ApplySetting(id)), preview, () => ShownSide(HomeScreen()));
        return _panel;
    }

    /// Opens or closes the settings beside the bar (or beside the drop), or by the tray icon when asked from there.
    private void OpenPanel(bool fromTray)
    {
        var panel = Panel();
        if (panel.IsOpen) { panel.Hide(); return; }
        var home = _float ? Fly().On : HomeScreen();
        var work = home.Work;
        var panelW = (int)Math.Ceiling(PanelLayout.Width * home.Scaling); var panelH = (int)Math.Ceiling(panel.HeightUnits() * home.Scaling);
        var r = _placed;
        if (fromTray || r.Width == 0 || !IsVisible)
        {
            // The tray is at the top of the screen on macOS and most Linux desktops: there, in the top right corner of the main screen.
            var main = Screens.Primary is { } p ? new Home(p.Bounds, p.WorkingArea, p.Scaling > 0 ? p.Scaling : 1, true) : home;
            panel.Toggle(main.Work.Right - 12, main.Work.Y + (int)Math.Ceiling(panel.HeightUnits() * main.Scaling) / 2 + 6, main.Work, main.Scaling);
        }
        else if (_float)
        {
            var roomLeft = _drop.X - work.X > work.Right - _drop.X;      // beside the drop, on the side of it with more room
            panel.Toggle(roomLeft ? r.X - 6 : r.Right + 6 + panelW, r.Y + r.Height / 2, work, home.Scaling);
        }
        else
        {
            switch (ShownSide(home))
            {
                case Side.Left: panel.Toggle(r.Right + 6 + panelW, r.Y + r.Height / 2, work, home.Scaling); break;
                case Side.Top: panel.Toggle(r.X + (r.Width + panelW) / 2, r.Bottom + 6 + panelH / 2, work, home.Scaling); break;
                case Side.Bottom: panel.Toggle(r.X + (r.Width + panelW) / 2, r.Y - 6 - panelH / 2, work, home.Scaling); break;
                default: panel.Toggle(r.X - 6, r.Y + r.Height / 2, work, home.Scaling); break;
            }
        }
        // While the panel is showing, keep the bar open so every change can be seen on it; the hover tick closes it afterwards.
        if (panel.IsOpen && !_float) { _hover.Update(true, DateTimeOffset.Now); SetTarget(OpenTarget); _hoverTimer.Start(); }
    }

    /// Called by the panel after every change. Sliders apply live; "saved" writes the file once the drag or the panel is done.
    private void ApplySetting(string id)
    {
        _rows = null;      // providers, limits or their order may have changed
        switch (id)
        {
            case "opacity" or "size": _placed = default; Render(); return;
            case "saved" or "tab": Save(); return;
            case "show": UpdateTray(); Render(); break;
            case "idle": _detail = false; if (_target > 0) SetTarget(OpenTarget); Render(); ApplyAlwaysOpen(); break;
            case "position": if (_settings.LockSide) { StopFloating(); Render(); } break;
            case "interval": ScheduleNext(); break;
            case "ontop": Topmost = _settings.KeepOnTop; break;
            case "forecast": RebuildForecasts(); Render(); break;
            case "fullscreen": UpdateFullscreen(); break;
            case "colors": UpdateTray(); Render(); break;
            case var _ when id.StartsWith("outline", StringComparison.Ordinal): Render(); break;
            case "refresh": StartRefresh(manual: true); return;
            case "update": OpenReleasePage(); return;
            case "side": StopFloating(); _placed = default; Render(); break;      // the bar was dragged to another edge in the preview
            case "reset":
                StopFloating(); _settings.TopFraction = 0.5; _settings.Side = Side.Right; _settings.ScreenX = _settings.ScreenY = null;
                _placed = default; Render(); break;      // the main monitor, right edge, middle
            case "exit": Save(); Dispatcher.UIThread.Post(Quit); return;
            case var _ when id.StartsWith("prov:", StringComparison.Ordinal): ProviderChanged(id[5..]); RebuildForecasts(); UpdateTray(); Render(); break;
            case var _ when id.StartsWith("limit:", StringComparison.Ordinal) || id.StartsWith("pick:", StringComparison.Ordinal) || id is "under" or "place" or "order":
                _placed = default; RebuildForecasts(); UpdateTray(); Render(); break;
        }
        Save();
    }

    /// The release page in the browser (macOS `open`, Linux `xdg-open`). Only this fixed address is ever opened.
    private static void OpenReleasePage()
    {
        try
        {
            var opener = OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open";
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(opener, UpdateCheck.PageUrl) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception e) { Program.Log("open release page", e); }
    }
}
