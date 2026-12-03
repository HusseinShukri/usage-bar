using Avalonia.Threading;
using UsageBar.Core;

namespace UsageBar.Desktop;

/// The readings: the Claude report file and the Codex app server, scheduled as on Windows (BarWindow.Feeds.cs there).
internal sealed partial class BarWindow
{
    private readonly CancellationTokenSource _closing = new();
    private readonly UsageHistory _history = new();
    private IReadOnlyList<ProviderUsage> _usage;
    private Dictionary<string, string> _forecasts = [];
    private CancellationTokenSource? _codexRun;
    private FileSystemWatcher? _reportWatcher;
    private DispatcherTimer? _refreshTimer, _codexDue, _reportDebounce;
    private bool _claudeBusy, _readAgain, _closed;
    private bool? _pendingCodex; // null: none; a coalesced manual request wins over an automatic one
    private long _nextCodex;
    private DateTimeOffset _nextMeterChange = DateTimeOffset.MaxValue;
    private TimeProvider _time = TimeProvider.System;

    private bool Enabled(string id) => _settings.Providers.Any(p => p.Id == id && p.Enabled);

    /// The executable the user connected: USAGEBAR_CODEX_EXE wins over the one saved from the menu.
    private string? CodexExe => Environment.GetEnvironmentVariable("USAGEBAR_CODEX_EXE") is { Length: > 0 } env ? env : _desktop.CodexPath;

    // Workers never touch UI state. An old worker cannot apply readings after shutdown.
    private void PostResult(Action apply)
    {
        if (_closed) return;
        Dispatcher.UIThread.Post(() => { if (!_closed) Guard("reading", apply); });
    }

    /// manual: the user asked (Refresh now, double-click, the refresh icon). The timer and the start are not manual, and read
    /// Codex only when "Read automatically" is on.
    private void StartRefresh(bool manual)
    {
        if (_demo) return;
        ReadClaude(); ReadCodex(manual);
        CheckForUpdate();
    }

    /// Once a day: is there a newer release? Only GitHub's public "latest release" answer is read (UpdateCheck); a test copy
    /// (USAGEBAR_DIR set) never asks and shows USAGEBAR_UPDATE instead.
    private DateTimeOffset _updateAsked;
    private void CheckForUpdate()
    {
        if (Environment.GetEnvironmentVariable("USAGEBAR_DIR") is { Length: > 0 })
        {
            if (_updateAsked != DateTimeOffset.MaxValue) { _updateAsked = DateTimeOffset.MaxValue; Model.Update = Environment.GetEnvironmentVariable("USAGEBAR_UPDATE"); }
            return;
        }
        if (DateTimeOffset.UtcNow - _updateAsked < UpdateCheck.Every) return;
        _updateAsked = DateTimeOffset.UtcNow;
        _ = Task.Run(async () =>
        {
            var newer = await UpdateCheck.CheckAsync(new HttpUsageClient(), Program.Version, _closing.Token).ConfigureAwait(false);
            if (newer is not null) PostResult(() => { Model.Update = newer; _panel?.RefreshReadings(); });
        });
    }

    private void ReadClaude()
    {
        if (!Enabled("claude")) return;
        if (_claudeBusy) { _readAgain = true; return; }
        _claudeBusy = true;
        _ = Task.Run(() =>
        {
            ProviderUsage usage;
            try { usage = ClaudeFeed.Read(AppPaths.Dir, DateTimeOffset.UtcNow); }
            catch (Exception) { usage = ProviderUsage.Empty("claude", "Claude", ProviderStatus.Unavailable); }
            PostResult(() =>
            {
                _claudeBusy = false;
                if (_readAgain) { _readAgain = false; ReadClaude(); }
                else if (Enabled("claude")) SetReading(usage);
            });
        });
    }

    private void ReadCodex(bool manual)
    {
        if (_demo || _closed || _quitting || !Enabled("codex")) return;
        if (!manual && !_desktop.CodexAuto)
        {
            // No automatic work is pending: retire only the initial placeholder, never a reading or an active manual run.
            if (_codexRun is null && _usage.Any(u => u.Id == "codex" && u.Status == ProviderStatus.Loading))
                SetReading(ProviderUsage.Empty("codex", "Codex", ProviderStatus.Waiting));
            return;
        }
        var exe = CodexExe;
        if (string.IsNullOrWhiteSpace(exe)) { SetReading(ProviderUsage.Empty("codex", "Codex", ProviderStatus.Waiting)); return; }
        var now = _clock.ElapsedMilliseconds;
        if (_codexRun is not null || now < _nextCodex)
        {
            _pendingCodex = manual || _pendingCodex == true;
            if (_codexRun is null) Due(TimeSpan.FromMilliseconds(_nextCodex - now));
            return;
        }
        ClearPendingCodex();
        _nextCodex = now + 60_000; // manual refresh and toggling the provider share this limit
        var run = _codexRun = new CancellationTokenSource();
        var folder = OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/";
        _ = Task.Run(async () =>
        {
            CodexReader.Run result;
            try { result = await CodexReader.ReadCheckedAsync(exe, folder, run.Token).ConfigureAwait(false); }
            catch (Exception) { result = new(ProviderUsage.Empty("codex", "Codex", ProviderStatus.Unavailable), null, false); }
            PostResult(() => CompleteCodex(run, result));
        });
    }

    private void CompleteCodex(CancellationTokenSource run, CodexReader.Run result)
    {
        var cancelled = run.IsCancellationRequested;
        _codexRun = null; run.Dispose();
        if (_closed) return;
        // A run whose processes could not all be confirmed gone stops the automatic reads until the user turns them on again.
        if (!result.Clean && _desktop.CodexAuto) ToggleCodexAuto();
        if (!cancelled && Enabled("codex")) SetReading(result.Usage, result.AccountScope);
        // Cancellation invalidates the old run; only an actual intervening request can start another.
        var pending = _pendingCodex; ClearPendingCodex();
        if (pending is { } manual) ReadCodex(manual);
    }

    private void ClearPendingCodex() { _codexDue?.Stop(); _pendingCodex = null; }

    private void CancelCodex() { ClearPendingCodex(); _codexRun?.Cancel(); }

    private void Due(TimeSpan wait)
    {
        _codexDue ??= new DispatcherTimer(DispatcherPriority.Background);
        _codexDue.Stop();
        _codexDue.Interval = wait;
        _codexDue.Tick -= OnCodexDue; _codexDue.Tick += OnCodexDue;
        _codexDue.Start();
    }

    private void OnCodexDue(object? sender, EventArgs e)
    {
        _codexDue?.Stop();
        var pending = _pendingCodex; _pendingCodex = null;
        if (pending is { } manual) Guard("codex", () => ReadCodex(manual));
    }

    private void SetReading(ProviderUsage current, string? scope = null)
    {
        if (current.Id == "codex") _history.Observe(current.AsOf(_time.GetUtcNow()), scope);
        _usage = _usage.Select(u => u.Id == current.Id ? current : u).ToArray(); // replace, never merge accounts or windows
        RefreshReadings();
    }

    private void RefreshReadings()
    {
        _rows = null;
        var now = _time.GetUtcNow();
        _nextMeterChange = DateTimeOffset.MaxValue;
        void Due(DateTimeOffset at) { if (at > now && at < _nextMeterChange) _nextMeterChange = at; }
        foreach (var u in _usage.Where(u => u.HasData && u.FetchedAt.HasValue))
        {
            var at = u.FetchedAt!.Value;
            Due(at + ProviderUsage.FreshFor); Due(at + ProviderUsage.KeepFor);
            foreach (var w in u.Windows) if (w.ResetsAt is { } reset) Due(reset);
        }
        RebuildForecasts(); UpdateTray(); Render(crisp: !_frameRequested);
        _panel?.RefreshReadings();
    }

    private bool _fullscreenHidden;

    private void Housekeeping()
    {
        if (ShowRequest.Take(AppPaths.Dir)) ShowFromSecondStart();
        if (_time.GetUtcNow() >= _nextMeterChange) RefreshReadings();
        else RefreshCountdown();
        KeepDropOnScreen();
        UpdateFullscreen();
        RecoverEdgeVisibility();
    }

    private IReadOnlyList<ProviderUsage> _countdownRows = [];
    private string _countdownDrawn = "";

    // These are exactly the reset strings DrawDetails paints, not the small-view ring selection. Reuse the drawn rows:
    // housekeeping must not refresh feeds, forecasts, the settings preview or the tray just to advance a countdown.
    private static string CountdownText(IReadOnlyList<ProviderUsage> rows, DateTimeOffset now) =>
        string.Join("|", rows.SelectMany(u => u.Listed).Select(w => Format.Reset(w, now)));

    private void RememberCountdown(IReadOnlyList<ProviderUsage> rows, DateTimeOffset now)
    {
        _countdownRows = rows;
        _countdownDrawn = CountdownText(rows, now);
    }

    private void RefreshCountdown()
    {
        if (_closed || _float || !IsVisible || _backendHidden || _fullscreenHidden || WindowState == Avalonia.Controls.WindowState.Minimized
            || (!_plain && _t < 1f) || _frameRequested || _crispTimer.IsEnabled || _dragging) return;
        if (_countdownDrawn != CountdownText(_countdownRows, _time.GetLocalNow()))
        {
            Render(crisp: true);
            _restTimer.Stop(); _restTimer.Start();
        }
    }

    private void ProviderChanged(string id)
    {
        if (_demo) return;
        if (id == "claude")
        {
            _readAgain = _claudeBusy;
            WatchReport();
            if (Enabled(id)) { ReadClaude(); return; }
        }
        else if (id == "codex")
        {
            if (Enabled(id)) { ReadCodex(manual: true); return; }
            CancelCodex();
        }
        SetReading(ProviderUsage.Empty(id, id == "claude" ? "Claude" : "Codex", ProviderStatus.Waiting));
    }

    private void WatchReport()
    {
        _reportWatcher?.Dispose(); _reportWatcher = null;
        if (!Enabled("claude")) return;
        try
        {
            AppPaths.EnsureDirectory(AppPaths.Dir);
            var w = _reportWatcher = new FileSystemWatcher(AppPaths.Dir, ClaudeFeed.ReportFileName) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            FileSystemEventHandler changed = (_, _) => Dispatcher.UIThread.Post(ReportChanged);
            w.Changed += changed; w.Created += changed; w.Deleted += changed; w.Renamed += (_, _) => Dispatcher.UIThread.Post(ReportChanged);
            w.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        { _reportWatcher?.Dispose(); _reportWatcher = null; } // regular reads still work without notifications
    }

    /// Several events arrive for one rename: read once, 200 ms after the last.
    private void ReportChanged()
    {
        if (_closed) return;
        _reportDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => { _reportDebounce!.Stop(); Guard("claude", ReadClaude); });
        _reportDebounce.Stop(); _reportDebounce.Start();
    }

    private void ScheduleNext()
    {
        _refreshTimer ??= new DispatcherTimer(DispatcherPriority.Background);
        _refreshTimer.Stop();
        _refreshTimer.Interval = TimeSpan.FromMinutes(_settings.IntervalMinutes);
        _refreshTimer.Tick -= OnRefreshTick; _refreshTimer.Tick += OnRefreshTick;
        _refreshTimer.Start();
    }

    private void OnRefreshTick(object? sender, EventArgs e) => Guard("refresh", () => StartRefresh(manual: false));

    private void CloseFeeds()
    {
        _closed = true;
        _closing.Cancel(); CancelCodex(); _reportWatcher?.Dispose();
        _refreshTimer?.Stop(); _codexDue?.Stop(); _reportDebounce?.Stop();
    }

    // ---- what is drawn -----------------------------------------------------------------------------------------------------

    /// The providers the user switched on, in their order, each with the limits chosen for the small view. Kept for up to a second:
    /// an animation asks for it several times a frame. Built afresh when new numbers arrive or a setting changes.
    private IReadOnlyList<ProviderUsage> Rows(DateTimeOffset now)
    {
        var tick = Environment.TickCount64;
        if (_rows is null || !ReferenceEquals(_rowsOf, _usage) || tick - _rowsAt >= 1000)
        { _rows = ProviderView.Select(_demo ? _usage : _usage.Select(u => u.AsOf(now)).ToList(), _settings.Providers); _rowsOf = _usage; _rowsAt = tick; }
        return _rows;
    }
    private IReadOnlyList<ProviderUsage>? _rows; private IReadOnlyList<ProviderUsage>? _rowsOf; private long _rowsAt;

    private void RebuildForecasts()
    {
        if (_demo) return;
        var now = _time.GetLocalNow(); var result = new Dictionary<string, string>();
        if (_settings.ShowForecast)
            foreach (var u in Rows(now).Where(u => u.Id == "codex" && u.Status == ProviderStatus.Ok && u.Primary is not null))
            {
                var p = u.Primary!;
                if (Forecast.TimeToLimit(_history.Samples(p.Id), now, p.ResetsAt) is { } eta)
                    result[u.Id] = Format.Forecast(eta);
            }
        _forecasts = result;
    }
}
