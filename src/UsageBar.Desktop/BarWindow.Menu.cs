using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using UsageBar.Core;
using UsageBar.Desktop.Painting;

namespace UsageBar.Desktop;

/// The short menu: a right-click on the bar and the tray / menu-bar icon. Everything about the bar's look and behaviour is in the
/// settings window (the gear, or "Settings…" here); this menu adds what only macOS and Linux need: connecting the codex program and
/// copying the Claude Code status-line setup (on Windows those are found on their own).
internal sealed partial class BarWindow
{
    private TrayIcon? _tray;
    private Func<string?> _programPath = static () => StablePath.Executable; // the program the Claude setup names

    private sealed record Entry(string Header, Action? Run = null, bool? Checked = null, IReadOnlyList<Entry>? Children = null, bool Enabled = true)
    {
        internal static readonly Entry Line = new("-");
        internal bool IsLine => ReferenceEquals(this, Line);
    }

    private List<Entry> MenuEntries(bool fromTray)
    {
        var list = new List<Entry>();
        foreach (var line in Summary()) list.Add(new Entry(line, Enabled: false));
        list.Add(Entry.Line);
        list.Add(new Entry("Settings…", Act("settings", () => OpenPanel(fromTray))));
        list.Add(new Entry("Refresh now", Act("refresh", () => StartRefresh(manual: true)), Enabled: !_demo));
        list.Add(Entry.Line);
        list.Add(_demo ? new Entry("Codex: sample data", Enabled: false) : new Entry(CodexExe is { Length: > 0 } exe ? "Codex: " + Shorten(exe) : "Codex: not connected", Children: CodexEntries()));
        // Greyed out when no program path would still exist after a restart (StablePath): there is nothing worth copying then.
        list.Add(new Entry("Copy Claude status-line setup", Act("clipboard", CopyClaudeSetup), Enabled: _programPath() is { Length: > 0 }));
        list.Add(Entry.Line);
        if (!_plain) list.Add(_settings.BarVisible ? new Entry("Hide bar", Act("hide", HideBar)) : new Entry("Show bar", Act("show", ShowBar)));
        list.Add(new Entry("Quit Usage Bar", Act("quit", Quit)));
        return list;
    }

    private static Action Act(string where, Action action) => () => Guard("menu: " + where, action);

    private List<Entry> CodexEntries()
    {
        var list = new List<Entry>();
        var current = CodexExe;
        foreach (var path in CodexPath.Candidates(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
            list.Add(new Entry("Use " + path, Act("codex", () => ConnectCodex(path)), path == current));
        list.Add(new Entry("Choose the codex file…", Act("codex", () => _ = ChooseCodexAsync())));
        list.Add(new Entry("Read automatically", Act("codex", ToggleCodexAuto), _desktop.CodexAuto));
        if (_desktop.CodexPath is not null) list.Add(new Entry("Disconnect Codex", Act("codex", () => ConnectCodex(null))));
        if (Environment.GetEnvironmentVariable("USAGEBAR_CODEX_EXE") is { Length: > 0 })
            list.Add(new Entry("(USAGEBAR_CODEX_EXE is set and wins)", Enabled: false));
        return list;
    }

    private void ToggleCodexAuto()
    {
        _desktop.CodexAuto = !_desktop.CodexAuto;
        _desktop.Save(AppPaths.DesktopPath);
        if (_desktop.CodexAuto) ReadCodex(manual: false);
        else if (_pendingCodex == false) ClearPendingCodex(); // a genuinely manual request survives opting out
    }

    private static string Shorten(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 1 && path.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    /// One line per provider: what the tray tooltip says on Windows.
    private IEnumerable<string> Summary()
    {
        var now = DateTimeOffset.Now;
        var word = Format.Caption(_settings.ShowRemaining);
        return Rows(now).Select(u =>
        {
            var p = u.Primary;
            if (p is null) return $"{u.Name}: {Format.Status(u).Headline}";
            string Pct(UsageWindow w) => Format.Value(w, _settings.ShowRemaining);
            var status = Format.Status(u).Headline; var tail = status.Length > 0 ? " · " + status : "";
            return u.Shown.Count > 1 ? $"{u.Name} {word}: {string.Join(", ", u.Shown.Select(w => $"{w.Label} {Pct(w)}"))}{tail}"
                                     : $"{u.Name}: {Pct(p)} {word} ({p.Label}){tail}";
        });
    }

    private void ConnectCodex(string? path)
    {
        _desktop.CodexPath = path;
        _desktop.Save(AppPaths.DesktopPath);
        _nextCodex = 0;
        CancelCodex();
        if (path is null) SetReading(ProviderUsage.Empty("codex", "Codex", ProviderStatus.Waiting));
        else ReadCodex(manual: true);
        UpdateTray();
    }

    private async Task ChooseCodexAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose the codex executable", AllowMultiple = false });
            if (files is [{ } file] && file.TryGetLocalPath() is { } path)
            {
                if (CodexPath.IsAcceptable(path)) ConnectCodex(path);
                else SetReading(ProviderUsage.Empty("codex", "Codex", ProviderStatus.Unavailable, "Not a codex executable"));
            }
        }
        catch (Exception e) { Program.Log("choose codex", e); }
    }

    private void CopyClaudeSetup()
    {
        if (_programPath() is not { Length: > 0 } exe || Clipboard is not { } clipboard) return;
        _ = clipboard.SetTextAsync(ClaudeSetup.StatusLine(exe, AppPaths.Dir));
    }

    // ---- showing the menu --------------------------------------------------------------------------------------------------

    private void OpenMenu()
    {
        var menu = new ContextMenu();
        foreach (var item in Build(MenuEntries(fromTray: false))) menu.Items.Add(item);
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; };
        menu.Open(_surface);
    }

    private static IEnumerable<Avalonia.Controls.Control> Build(IEnumerable<Entry> entries)
    {
        foreach (var e in entries)
        {
            if (e.IsLine) { yield return new Separator(); continue; }
            var item = new MenuItem { Header = e.Header, IsEnabled = e.Enabled };
            if (e.Checked is { } on) { item.ToggleType = MenuItemToggleType.CheckBox; item.IsChecked = on; }
            if (e.Children is { } children) foreach (var child in Build(children)) item.Items.Add(child);
            else if (e.Run is { } run) item.Click += (_, _) => run();
            yield return item;
        }
    }

    private static NativeMenu BuildNative(IEnumerable<Entry> entries)
    {
        var menu = new NativeMenu();
        foreach (var e in entries)
        {
            if (e.IsLine) { menu.Items.Add(new NativeMenuItemSeparator()); continue; }
            var item = new NativeMenuItem(e.Header) { IsEnabled = e.Enabled };
            if (e.Checked is { } on) { item.ToggleType = MenuItemToggleType.CheckBox; item.IsChecked = on; }
            if (e.Children is { } children) item.Menu = BuildNative(children);
            else if (e.Run is { } run) item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        return menu;
    }

    private void CreateTray()
    {
        try
        {
            _tray = new TrayIcon { Icon = TrayRings() ?? AppIcon.Window(), ToolTipText = "Usage Bar", IsVisible = true };
            _tray.Clicked += (_, _) => Guard("tray", () => { if (_settings.BarVisible) HideBar(); else ShowBar(); });
            UpdateTray();
        }
        catch (Exception e) { Program.Log("tray icon", e); _tray = null; }   // no tray host (GNOME without AppIndicator): the bar's menu still works
    }

    private void UpdateTray()
    {
        if (_tray is null) return;
        var tip = "Usage Bar\n" + string.Join("\n", Summary());
        _tray.ToolTipText = tip.Length > 127 ? tip[..127] : tip;
        _tray.Menu = BuildNative(MenuEntries(fromTray: true));
        if (TrayRings() is { } icon) _tray.Icon = icon;
    }

    private string? _trayDrawn;

    /// The tray icon: the two rings of the bar, as on Windows. Drawn again only when what it shows changed.
    private WindowIcon? TrayRings()
    {
        try
        {
            var rows = Rows(DateTimeOffset.Now);
            var key = string.Join("|", rows.Select(u => $"{u.Id}:{u.Status}:{string.Join(",", u.Shown.Select(w => w.Id + "=" + Math.Round(w.UsedPercent)))}"))
                + $"|{_settings.ShowRemaining}|{_settings.MonoColors}|{_settings.ColorBlindSafe}";
            if (key == _trayDrawn && _tray?.Icon is not null) return null;
            const int size = 44;      // macOS menu bar 22 pt at 2x, Linux trays scale it down
            using var rings = SkiaPainter.TrayRings(rows, _settings.ShowRemaining, size, _settings.MonoColors, _settings.ColorBlindSafe);
            using var data = rings.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            _trayDrawn = key;
            return new WindowIcon(new MemoryStream(data.ToArray()));
        }
        catch (Exception e) { Program.Log("tray rings", e); return null; }
    }
}
