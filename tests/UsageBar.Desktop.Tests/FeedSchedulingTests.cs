using System.Reflection;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using UsageBar.Core;
using Xunit;

namespace UsageBar.Desktop.Tests;

[CollectionDefinition("feed scheduling", DisableParallelization = true)]
public sealed class FeedSchedulingCollection { }

/// Production scheduling callbacks on Avalonia's headless UI thread. No Start(), real feeds, CLI discovery or processes.
[Collection("feed scheduling")]
public sealed class FeedSchedulingTests
{
    [AvaloniaFact]
    public void An_opted_out_startup_is_waiting_not_permanently_loading()
    {
        using var h = new Harness();
        var next = h.Get<long>("_nextCodex");
        h.Read(manual: false);
        var codex = Assert.Single(h.Get<IReadOnlyList<ProviderUsage>>("_usage"), u => u.Id == "codex");
        Assert.Equal(ProviderStatus.Waiting, codex.Status);
        Assert.Null(h.Get<CancellationTokenSource?>("_codexRun"));
        Assert.Null(h.Get<DispatcherTimer?>("_codexDue"));
        Assert.Equal(next, h.Get<long>("_nextCodex"));
    }

    [AvaloniaFact]
    public void Automatic_opt_out_does_not_erase_a_successful_manual_reading()
    {
        using var h = new Harness();
        var reading = new ProviderUsage("codex", "Codex", [new("5h", 37, h.Time.GetUtcNow().AddHours(2))], ProviderStatus.Ok, h.Time.GetUtcNow());
        h.Set("_usage", new[] { reading });
        h.Read(manual: false);
        Assert.Same(reading, Assert.Single(h.Get<IReadOnlyList<ProviderUsage>>("_usage")));
        Assert.Null(h.Get<CancellationTokenSource?>("_codexRun"));
    }

    [AvaloniaFact]
    public void Opting_out_during_an_active_manual_run_does_not_replace_its_placeholder()
    {
        using var h = new Harness();
        var run = new CancellationTokenSource();
        h.Set("_codexRun", run);
        h.Read(manual: false);
        Assert.Equal(ProviderStatus.Loading, Assert.Single(h.Get<IReadOnlyList<ProviderUsage>>("_usage"), u => u.Id == "codex").Status);
        Assert.Same(run, h.Get<CancellationTokenSource?>("_codexRun"));
    }

    [AvaloniaFact]
    public void A_deferred_automatic_read_rechecks_opt_in_when_the_timer_fires()
    {
        using var h = new Harness();
        h.Desktop.CodexAuto = true;
        h.Read(manual: false);
        Assert.True(h.Due.IsEnabled);

        h.Desktop.CodexAuto = false; // also covers a preference change without a timer-cancellation callback
        h.FireDue();

        Assert.False(h.Due.IsEnabled);
        Assert.Null(h.Get<CancellationTokenSource?>("_codexRun"));
    }

    [AvaloniaFact]
    public void Disabling_automatic_reads_cancels_a_deferred_automatic_request()
    {
        using var h = new Harness();
        h.Desktop.CodexAuto = true;
        h.Read(manual: false);
        h.Call("ToggleCodexAuto");
        Assert.False(h.Due.IsEnabled);
        Assert.Null(h.Get<bool?>("_pendingCodex"));
        Assert.False(DesktopSettings.Load(AppPaths.DesktopPath).CodexAuto);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_manual_request_survives_coalescing_and_disabling_automatic_reads(bool manualFirst)
    {
        using var h = new Harness();
        h.Desktop.CodexAuto = true;
        h.Read(manualFirst); h.Read(!manualFirst);
        h.Call("ToggleCodexAuto");
        Assert.True(h.Due.IsEnabled);
        h.FireDue(); // still throttled, so the preserved manual request must be scheduled again
        Assert.True(h.Due.IsEnabled);
        Assert.True(h.Get<bool?>("_pendingCodex"));
    }

    [AvaloniaFact]
    public void Enabling_automatic_reads_queues_an_automatic_not_a_manual_request()
    {
        using var h = new Harness();
        h.Call("ToggleCodexAuto");
        Assert.True(h.Desktop.CodexAuto);
        Assert.False(h.Get<bool?>("_pendingCodex"));
        h.Call("ToggleCodexAuto");
        Assert.False(h.Due.IsEnabled);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_a_genuinely_manual_deferred_request_dispatches_after_opt_out_at_the_deadline(bool manual)
    {
        using var h = new Harness();
        h.Desktop.CodexAuto = true;
        h.Read(manual);
        h.Desktop.CodexAuto = false;
        h.Set("_nextCodex", 0L);
        h.FireDue();
        Assert.Equal(manual, h.Get<CancellationTokenSource?>("_codexRun") is not null);
        Assert.Equal(manual, h.Get<long>("_nextCodex") > 0);
        Assert.False(h.Due.IsEnabled);
        Assert.Null(h.Get<bool?>("_pendingCodex"));
        // The captured path cannot pass CodexReader validation; this exercises dispatch without launching a process.
    }

    [AvaloniaTheory]
    [InlineData("provider", false)]
    [InlineData("provider", true)]
    [InlineData("disconnect", false)]
    [InlineData("disconnect", true)]
    [InlineData("close", false)]
    [InlineData("close", true)]
    public void Discarding_a_connection_or_provider_or_quitting_discards_pending_work(string change, bool manual)
    {
        using var h = new Harness();
        h.Desktop.CodexAuto = true;
        h.Read(manual);
        if (change == "provider")
        {
            h.Settings.Providers.Single(p => p.Id == "codex").Enabled = false;
            h.Call("ProviderChanged", "codex");
        }
        else if (change == "disconnect") h.Call("ConnectCodex", (object?)null);
        else h.Call("CloseFeeds");
        Assert.False(h.Due.IsEnabled);
        Assert.Null(h.Get<bool?>("_pendingCodex"));
        h.FireDue(); // an already posted timer event must not resurrect the discarded request
        Assert.False(h.Due.IsEnabled);
    }

    [AvaloniaFact]
    public void Closed_feeds_refuse_new_manual_work()
    {
        using var h = new Harness();
        h.Read(manual: true);
        h.Call("CloseFeeds");
        h.Read(manual: true);
        Assert.False(h.Due.IsEnabled);
        Assert.Null(h.Get<bool?>("_pendingCodex"));
    }

    [AvaloniaFact]
    public void A_cancelled_completion_is_not_a_fresh_manual_request()
    {
        using var h = new Harness();
        var run = new CancellationTokenSource();
        h.Set("_codexRun", run);
        run.Cancel();
        h.Complete(run);
        Assert.Null(h.Get<DispatcherTimer?>("_codexDue"));
        Assert.Null(h.Get<bool?>("_pendingCodex"));
        Assert.All(h.Get<IReadOnlyList<ProviderUsage>>("_usage"), u => Assert.Empty(u.Windows));
    }

    [AvaloniaFact]
    public void An_explicit_reconnection_waits_for_the_cancelled_worker_without_losing_its_request()
    {
        using var h = new Harness();
        var run = new CancellationTokenSource();
        h.Set("_codexRun", run);
        h.Call("ConnectCodex", h.Desktop.CodexPath);
        Assert.True(run.IsCancellationRequested);
        Assert.True(h.Get<bool?>("_pendingCodex"));
        h.HoldThrottle();
        h.Complete(run);
        Assert.True(h.Due.IsEnabled);
        Assert.True(h.Get<bool?>("_pendingCodex"));
    }

    [AvaloniaTheory]
    [InlineData("provider")]
    [InlineData("disconnect")]
    [InlineData("close")]
    public void Late_results_cannot_resurrect_discarded_work_or_apply_an_old_account(string change)
    {
        using var h = new Harness();
        var run = new CancellationTokenSource();
        h.Set("_codexRun", run);
        h.Read(manual: true);
        if (change == "provider")
        {
            h.Settings.Providers.Single(p => p.Id == "codex").Enabled = false;
            h.Call("ProviderChanged", "codex");
        }
        else if (change == "disconnect") h.Call("ConnectCodex", (object?)null);
        else h.Call("CloseFeeds");
        h.Complete(run);
        Assert.Null(h.Get<CancellationTokenSource?>("_codexRun"));
        Assert.Null(h.Get<bool?>("_pendingCodex"));
        Assert.False(h.Get<DispatcherTimer?>("_codexDue")?.IsEnabled == true);
        Assert.All(h.Get<IReadOnlyList<ProviderUsage>>("_usage"), u => Assert.Empty(u.Windows));
    }

    [AvaloniaTheory]
    [InlineData("2.00:00:30", Side.Right, false)]
    [InlineData("02:00:30", Side.Right, false)]
    [InlineData("00:05:30", Side.Right, false)]
    [InlineData("00:05:30", Side.Top, false)]
    [InlineData("00:05:30", Side.Right, true)]
    public void A_stationary_expanded_countdown_repaints_only_when_its_displayed_text_changes(string untilReset, Side side, bool plain)
    {
        using var h = new Harness(plain);
        h.Settings.Side = side;
        var reset = h.Time.GetUtcNow() + TimeSpan.Parse(untilReset, System.Globalization.CultureInfo.InvariantCulture);
        h.Present(new UsageWindow("5h", 75, reset));
        var before = h.Get<SkiaSharp.SKBitmap>("_frame").Bytes;
        var rows = h.Get<IReadOnlyList<ProviderUsage>>("_rows");
        h.Set("_rowsAt", Environment.TickCount64 - 2000); // an expired projection cache must not rebuild on an idle tick
        var forecasts = h.Get<Dictionary<string, string>>("_forecasts");
        var stateBoundary = h.Get<DateTimeOffset>("_nextMeterChange");
        h.Call("OnRest"); // production keeps the screen bitmap after releasing its render scratch frame

        h.Time.Advance(TimeSpan.FromSeconds(1));
        for (var i = 0; i < 100; i++) h.Call("Housekeeping");
        Assert.Null(h.Get<SkiaSharp.SKBitmap?>("_frame"));
        Assert.Same(rows, h.Get<IReadOnlyList<ProviderUsage>>("_rows"));

        h.Time.Advance(TimeSpan.FromSeconds(30));
        h.Call("Housekeeping");
        var after = h.Get<SkiaSharp.SKBitmap?>("_frame");
        Assert.NotNull(after);
        Assert.False(before.SequenceEqual(after.Bytes), "the retained picture must show the new Format.Reset text");
        Assert.Same(forecasts, h.Get<Dictionary<string, string>>("_forecasts"));
        Assert.Equal(stateBoundary, h.Get<DateTimeOffset>("_nextMeterChange"));
        Assert.Null(h.Get<CancellationTokenSource?>("_codexRun"));
        Assert.False(h.Get<bool>("_claudeBusy"));
        Assert.Null(h.Get<DispatcherTimer?>("_refreshTimer"));
        Assert.False(h.Get<DispatcherTimer>("_crispTimer").IsEnabled); // one crisp repaint, not a new animation/GC cycle
        Assert.True(h.Get<DispatcherTimer>("_restTimer").IsEnabled); // still hand back the render scratch frame at rest

        h.Call("OnRest");
        for (var i = 0; i < 100; i++) h.Call("Housekeeping");
        Assert.Null(h.Get<SkiaSharp.SKBitmap?>("_frame"));
    }

    [AvaloniaTheory]
    [InlineData("hidden")]
    [InlineData("collapsed")]
    [InlineData("peek")]
    [InlineData("floating")]
    [InlineData("minimized")]
    [InlineData("backend-hidden")]
    [InlineData("fullscreen-hidden")]
    [InlineData("animation")]
    [InlineData("crisp")]
    [InlineData("dragging")]
    [InlineData("closed")]
    public void Countdowns_do_not_repaint_when_details_are_not_visible_or_a_frame_is_already_due(string state)
    {
        using var h = new Harness();
        h.Present(new UsageWindow("5h", 75, h.Time.GetUtcNow().AddMinutes(5).AddSeconds(30)));
        switch (state)
        {
            case "hidden": h.Settings.BarVisible = false; h.Window.Hide(); break;
            case "collapsed": h.Set("_t", 0f); h.Set("_target", 0f); h.Call("Render", true); break;
            case "peek":
                h.Settings.SlimIdle = true; h.Settings.DetailsOnClick = true;
                h.Set("_t", .4f); h.Set("_target", .4f); h.Call("Render", true); break;
            case "floating": h.Set("_float", true); break;
            case "minimized": h.Window.WindowState = Avalonia.Controls.WindowState.Minimized; break;
            case "backend-hidden": h.Set("_backendHidden", true); break;
            case "fullscreen-hidden": h.Set("_fullscreenHidden", true); break;
            case "animation": h.Set("_frameRequested", true); break;
            case "crisp": h.Get<DispatcherTimer>("_crispTimer").Start(); break;
            case "dragging": h.Set("_dragging", true); break;
            case "closed": h.Call("CloseFeeds"); break;
        }
        h.Call("OnRest");
        h.Time.Advance(TimeSpan.FromSeconds(31));
        // Isolate countdown eligibility from the separate housekeeping recovery/fullscreen policies.
        for (var i = 0; i < 100; i++) h.Call("RefreshCountdown");
        Assert.Null(h.Get<SkiaSharp.SKBitmap?>("_frame"));
    }

    [AvaloniaTheory]
    [InlineData("waiting")]
    [InlineData("empty")]
    [InlineData("subminute")]
    [InlineData("no-data")]
    public void Static_reset_text_and_the_subminute_bucket_do_not_cause_idle_repaints(string shape)
    {
        using var h = new Harness();
        var windows = shape switch
        {
            "waiting" => new[] { new UsageWindow("5h", 0, null) },
            "empty" => new[] { new UsageWindow("Spend", 75, null, Key: "spend") },
            "subminute" => new[] { new UsageWindow("5h", 75, h.Time.GetUtcNow().AddSeconds(30)) },
            _ => Array.Empty<UsageWindow>()
        };
        h.Present(windows);
        h.Call("OnRest");
        h.Time.Advance(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 100; i++) h.Call("Housekeeping");
        Assert.Null(h.Get<SkiaSharp.SKBitmap?>("_frame"));
        Assert.Equal(TimeSpan.FromSeconds(2), h.Get<DispatcherTimer>("_houseTimer").Interval);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Countdown_tracking_uses_the_expanded_list_not_only_the_rings_or_hidden_limits(bool hidden)
    {
        using var h = new Harness();
        if (hidden) h.Settings.Providers.Single(p => p.Id == "codex").Hidden.Add("fourth");
        h.Present(new("First", 50, null), new("Second", 50, null), new("Third", 50, null),
            new("Fourth", 25, h.Time.GetUtcNow().AddMinutes(5).AddSeconds(30), Key: "fourth"));
        var row = Assert.Single(h.Get<IReadOnlyList<ProviderUsage>>("_rows"));
        Assert.DoesNotContain(row.Shown, w => w.Id == "fourth");
        Assert.Equal(!hidden, row.Listed.Any(w => w.Id == "fourth"));
        h.Call("OnRest");
        h.Time.Advance(TimeSpan.FromSeconds(31));
        h.Call("Housekeeping");
        Assert.Equal(!hidden, h.Get<SkiaSharp.SKBitmap?>("_frame") is not null);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unclean_completion_disables_only_automatic_pending_work(bool manual)
    {
        using var h = new Harness();
        h.Desktop.CodexAuto = true;
        var run = new CancellationTokenSource();
        h.Set("_codexRun", run);
        h.Read(manual);
        h.Complete(run, clean: false);
        Assert.False(h.Desktop.CodexAuto);
        Assert.Equal(manual, h.Get<bool?>("_pendingCodex") == true);
        Assert.Equal(manual, h.Get<DispatcherTimer?>("_codexDue")?.IsEnabled == true);
    }

    [AvaloniaFact]
    public void A_reset_boundary_expires_the_report_without_polling_or_inventing_a_refill()
    {
        using var h = new Harness();
        h.Present(new UsageWindow("5h", 75, h.Time.GetUtcNow().AddSeconds(30)));
        h.Call("OnRest");
        h.Time.Advance(TimeSpan.FromSeconds(31));
        h.Call("Housekeeping");
        Assert.NotNull(h.Get<SkiaSharp.SKBitmap?>("_frame"));
        Assert.All(h.Get<IReadOnlyList<ProviderUsage>>("_rows"), u => Assert.Empty(u.Windows));
        Assert.Null(h.Get<CancellationTokenSource?>("_codexRun"));
        Assert.False(h.Get<bool>("_claudeBusy"));
    }

    [AvaloniaFact]
    public void The_Claude_setup_is_offered_only_when_there_is_a_program_path_worth_recording()
    {
        using var h = new Harness();
        h.Set("_programPath", (Func<string?>)(() => "/Users/u/Applications/UsageBar.app/Contents/MacOS/UsageBar"));
        Assert.True(h.MenuEnabled("Copy Claude status-line setup"));
        h.Set("_programPath", (Func<string?>)(() => null));
        Assert.False(h.MenuEnabled("Copy Claude status-line setup"));
    }

    [AvaloniaFact]
    public async Task The_copied_Claude_setup_names_the_program_path_worth_recording()
    {
        using var h = new Harness();
        const string installed = "/Users/u/Applications/UsageBar.app/Contents/MacOS/UsageBar";
        h.Set("_programPath", (Func<string?>)(() => installed));
        h.Call("CopyClaudeSetup");
        var copied = await h.Window.Clipboard!.TryGetTextAsync();
        Assert.Equal(ClaudeSetup.StatusLine(installed, AppPaths.Dir), copied);
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        internal void Advance(TimeSpan elapsed) => _now += elapsed;
    }

    private sealed class Harness : IDisposable
    {
        internal readonly BarWindow Window;
        internal readonly BarSettings Settings;
        internal readonly DesktopSettings Desktop;
        internal readonly ManualTime Time = new();
        private readonly string _dir;
        private readonly Dictionary<string, string?> _environment = [];
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        internal Harness(bool plain = false)
        {
            var scratch = Environment.GetEnvironmentVariable("USAGEBAR_DIR");
            Assert.False(string.IsNullOrWhiteSpace(scratch));
            _dir = Directory.CreateDirectory(Path.Combine(scratch!, "scheduling-" + Guid.NewGuid().ToString("N"))).FullName;
            foreach (var key in new[] { "USAGEBAR_DIR", "USAGEBAR_CODEX_EXE", "TMP", "TEMP", "TMPDIR" })
            {
                _environment[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, key == "USAGEBAR_CODEX_EXE" ? "" : _dir);
            }
            var settings = new BarSettings().Normalize();
            foreach (var provider in settings.Providers) provider.Enabled = provider.Id == "codex";
            settings.HideInFullscreen = false;
            settings.Save(AppPaths.SettingsPath);
            // Intentionally absent and not named codex: even an unexpected worker can never start an executable.
            new DesktopSettings { CodexPath = Path.Combine(_dir, "not-an-executable") }.Save(AppPaths.DesktopPath);
            Window = new BarWindow(demo: false, plain, new ClassicDesktopStyleApplicationLifetime());
            Settings = Get<BarSettings>("_settings");
            Desktop = Get<DesktopSettings>("_desktop");
            Set("_time", Time);
            HoldThrottle();
        }

        internal void Present(params UsageWindow[] windows)
        {
            Set("_usage", new ProviderUsage[] { new("codex", "Codex", windows, ProviderStatus.Ok, Time.GetUtcNow()) });
            // --window paints expanded details even when its docked spring is at zero.
            var t = Get<bool>("_plain") ? 0f : 1f;
            Set("_t", t); Set("_target", t);
            Window.Show();
            Call("RefreshReadings");
        }

        internal void HoldThrottle() => Set("_nextCodex", Get<System.Diagnostics.Stopwatch>("_clock").ElapsedMilliseconds + 60_000);
        internal void Complete(CancellationTokenSource run, bool clean = true) => Call("CompleteCodex", run,
            new CodexReader.Run(clean ? new("codex", "Codex", [new("5h", 75, Time.GetUtcNow().AddHours(2))], ProviderStatus.Ok, Time.GetUtcNow())
                : ProviderUsage.Empty("codex", "Codex", ProviderStatus.Unavailable), clean ? "synthetic" : null, clean));
        internal DispatcherTimer Due => Get<DispatcherTimer>("_codexDue");
        internal void Read(bool manual) => Call("ReadCodex", manual);
        internal void FireDue() => Call("OnCodexDue", null, EventArgs.Empty);
        internal T Get<T>(string name) => (T)typeof(BarWindow).GetField(name, Private)!.GetValue(Window)!;
        internal void Set(string name, object? value) => typeof(BarWindow).GetField(name, Private)!.SetValue(Window, value);
        internal void Call(string name, params object?[] args) => typeof(BarWindow).GetMethod(name, Private)!.Invoke(Window, args);

        /// Whether the bar's right-click menu offers this entry (false when it is greyed out).
        internal bool MenuEnabled(string header)
        {
            var entries = (System.Collections.IEnumerable)typeof(BarWindow).GetMethod("MenuEntries", Private)!.Invoke(Window, [false])!;
            var entry = entries.Cast<object>().Single(e => (string)e.GetType().GetProperty("Header")!.GetValue(e)! == header);
            return (bool)entry.GetType().GetProperty("Enabled")!.GetValue(entry)!;
        }

        public void Dispose()
        {
            Call("CloseFeeds");
            Get<CancellationTokenSource?>("_codexRun")?.Dispose();
            foreach (var timer in new[] { "_houseTimer", "_hoverTimer", "_crispTimer", "_restTimer" }) Get<DispatcherTimer>(timer).Stop();
            Set("_quitting", true);
            Window.Close();
            Get<SkiaSharp.SKBitmap?>("_frame")?.Dispose();
            Get<Avalonia.Media.Imaging.WriteableBitmap?>("_bitmap")?.Dispose();
            foreach (var (key, value) in _environment) Environment.SetEnvironmentVariable(key, value);
            Directory.Delete(_dir, true);
        }
    }
}
