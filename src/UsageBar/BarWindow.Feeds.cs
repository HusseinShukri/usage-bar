using UsageBar.Core;

namespace UsageBar;

internal sealed partial class BarWindow
{
    private readonly Queue<Action> _inbox = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly UsageHistory _history = new();
    private readonly string? _codexExe = Environment.GetEnvironmentVariable("USAGEBAR_CODEX_EXE");
    private CancellationTokenSource? _codexRun;
    private FileSystemWatcher? _reportWatcher;
    private bool _claudeBusy, _readAgain, _closed;
    private long _nextCodex;
    private DateTimeOffset _nextMeterChange = DateTimeOffset.MaxValue;

    private bool Enabled(string id) => _settings.Providers.Any(p => p.Id == id && p.Enabled);

    // Workers never touch UI state. An old worker cannot apply readings after shutdown.
    private void PostResult(Action apply)
    {
        lock (_inbox)
        {
            if (_closed) return;
            _inbox.Enqueue(apply);
            Native.PostMessageW(_hwnd, MsgFetched, 0, 0);
        }
    }

    private void OnFetched()
    {
        while (true)
        {
            Action? apply;
            lock (_inbox) { if (!_inbox.TryDequeue(out apply)) return; }
            apply();
        }
    }

    private void StartRefresh()
    {
        if (_demo) return;
        ReadClaude(); ReadCodex();
        if (_updateAsked == DateTimeOffset.MaxValue || DateTimeOffset.UtcNow - _updateAsked < UpdateCheck.Every) return;
        _updateAsked = DateTimeOffset.UtcNow;
        _ = Task.Run(async () =>
        {
            var newer = await UpdateCheck.CheckAsync(new HttpUsageClient(), Program.Version, _closing.Token).ConfigureAwait(false);
            if (newer is not null) PostResult(() => { _model.Update = newer; _panel.RefreshReadings(); });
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
            try { usage = ClaudeFeed.Read(Dir, DateTimeOffset.UtcNow); }
            catch (Exception) { usage = ProviderUsage.Empty("claude", "Claude", ProviderStatus.Unavailable); }
            PostResult(() =>
            {
                _claudeBusy = false;
                if (_readAgain) { _readAgain = false; ReadClaude(); }
                else if (Enabled("claude")) SetReading(usage);
            });
        });
    }

    private void ReadCodex()
    {
        if (!Enabled("codex") || _codexRun is not null) return;
        if (string.IsNullOrWhiteSpace(_codexExe)) { SetReading(ProviderUsage.Empty("codex", "Codex", ProviderStatus.Waiting)); return; }
        var now = _clock.ElapsedMilliseconds;
        if (now < _nextCodex) { Native.SetTimer(_hwnd, TimerCodexDue, (uint)(_nextCodex - now), 0); return; }
        Native.KillTimer(_hwnd, TimerCodexDue);
        _nextCodex = now + 60_000; // manual refresh and toggling the provider share this limit
        var run = _codexRun = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            (ProviderUsage Usage, string? AccountScope) result;
            try { result = await CodexUsage.ReadAsync(_codexExe, Environment.SystemDirectory, run.Token).ConfigureAwait(false); }
            catch (Exception) { result = (ProviderUsage.Empty("codex", "Codex", ProviderStatus.Unavailable), null); }
            PostResult(() =>
            {
                bool cancelled = run.IsCancellationRequested;
                _codexRun = null; run.Dispose();
                if (!Enabled("codex")) return;
                if (cancelled) ReadCodex(); else SetReading(result.Usage, result.AccountScope);
            });
        });
    }

    private void SetReading(ProviderUsage current, string? scope = null)
    {
        if (current.Id == "codex") _history.Observe(current.AsOf(DateTimeOffset.UtcNow), scope);
        _usage = _usage.Select(u => u.Id == current.Id ? current : u).ToArray(); // replace, never merge accounts or windows
        RefreshReadings();
    }

    private void RefreshReadings()
    {
        _rows = null;
        var now = DateTimeOffset.UtcNow;
        _nextMeterChange = DateTimeOffset.MaxValue;
        void Due(DateTimeOffset at) { if (at > now && at < _nextMeterChange) _nextMeterChange = at; }
        foreach (var u in _usage.Where(u => u.HasData && u.FetchedAt.HasValue))
        {
            var at = u.FetchedAt!.Value;
            Due(at + ProviderUsage.FreshFor); Due(at + ProviderUsage.KeepFor);
            foreach (var w in u.Windows) if (w.ResetsAt is { } reset) Due(reset);
        }
        RebuildForecasts(); TrayUpdate(); Render(); _panel.RefreshReadings();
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
            if (Enabled(id)) { ReadCodex(); return; }
            Native.KillTimer(_hwnd, TimerCodexDue);
            _codexRun?.Cancel();
        }
        SetReading(ProviderUsage.Empty(id, id == "claude" ? "Claude" : "Codex", ProviderStatus.Waiting));
    }

    private void WatchReport()
    {
        _reportWatcher?.Dispose(); _reportWatcher = null;
        if (!Enabled("claude")) return;
        try
        {
            Directory.CreateDirectory(Dir);
            var w = _reportWatcher = new FileSystemWatcher(Dir, ClaudeFeed.ReportFileName) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            FileSystemEventHandler changed = (_, _) => Native.PostMessageW(_hwnd, MsgReport, 0, 0);
            w.Changed += changed; w.Created += changed; w.Deleted += changed; w.Renamed += (_, _) => Native.PostMessageW(_hwnd, MsgReport, 0, 0);
            w.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        { _reportWatcher?.Dispose(); _reportWatcher = null; } // regular reads still work without notifications
    }

    private void CloseFeeds()
    {
        lock (_inbox) { _closed = true; _inbox.Clear(); }
        _closing.Cancel(); _codexRun?.Cancel(); _reportWatcher?.Dispose();
    }

    private void ScheduleNext() => Native.SetTimer(_hwnd, TimerRefresh, (uint)TimeSpan.FromMinutes(_settings.IntervalMinutes).TotalMilliseconds, 0);
}
