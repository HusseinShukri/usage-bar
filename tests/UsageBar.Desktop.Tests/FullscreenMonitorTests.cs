using UsageBar.Core;
using UsageBar.Desktop;
using Xunit;

namespace UsageBar.Desktop.Tests;

/// All observations, monitors and scheduling queues here are synthetic; no native window-system calls.
public sealed class FullscreenMonitorTests
{
    private static readonly Box Screen = new(0, 0, 1920, 1080);
    private static FullscreenContext Visible => new(false, true, false, true, true, false, Screen);

    [Fact]
    public void An_eligible_update_queues_native_work_and_applies_only_on_the_ui_callback()
    {
        using var h = new Harness();
        h.Monitor.Update();
        Assert.Single(h.Work);
        Assert.Equal(0, h.Probes);
        Assert.Empty(h.Applied);
        h.RunWorker();
        Assert.Equal(1, h.Probes);
        Assert.Empty(h.Applied);
        Assert.Single(h.Ui);
        h.RunUi();
        Assert.Equal([true], h.Applied);
        Assert.False(h.Monitor.InFlight);
    }

    [Fact]
    public void Repeated_ticks_do_not_queue_workers_while_the_first_is_pending()
    {
        using var h = new Harness();
        for (var i = 0; i < 1000; i++) h.Monitor.Update();
        Assert.Single(h.Work);
        Assert.True(h.Monitor.InFlight);
    }

    [Fact]
    public void A_blocked_probe_does_not_create_waiters_or_overlapping_calls()
    {
        using var h = new Harness();
        h.Probe = (_, _) =>
        {
            for (var i = 0; i < 1000; i++) h.Monitor.Update();
            Assert.Empty(h.Work);
            Assert.Equal(1, h.Probes);
            return true;
        };
        h.Monitor.Update(); h.RunWorker(); h.RunUi();
        Assert.Empty(h.Work);
        Assert.Equal(1, h.Probes);
    }

    [Fact]
    public void An_undelivered_ui_callback_holds_the_single_flight_slot()
    {
        using var h = new Harness();
        h.Monitor.Update(); h.RunWorker();
        for (var i = 0; i < 1000; i++) h.Monitor.Update();
        Assert.Empty(h.Work);
        Assert.Single(h.Ui);
        h.RunUi();
        h.Monitor.Update();
        Assert.Single(h.Work);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("plain")]
    [InlineData("user-hidden")]
    [InlineData("not-shown")]
    [InlineData("closing")]
    [InlineData("invalid-monitor")]
    [InlineData("invalid-units")]
    public void Ineligible_contexts_do_not_queue_or_probe(string reason)
    {
        using var h = new Harness();
        h.Current = reason switch
        {
            "disabled" => Visible with { Enabled = false },
            "plain" => Visible with { Plain = true },
            "user-hidden" => Visible with { BarVisible = false, IsVisible = false },
            "not-shown" => Visible with { IsVisible = false },
            "closing" => Visible with { Closing = true },
            "invalid-monitor" => Visible with { Monitor = default },
            _ => Visible with { MacPointsPerUnit = double.NaN },
        };
        h.Monitor.Update();
        Assert.Empty(h.Work);
        Assert.Equal(0, h.Probes);
    }

    [Fact]
    public void Unsupported_platform_short_circuits_before_screen_capture_or_scheduling()
    {
        using var h = new Harness(supported: false);
        h.Monitor.Update();
        Assert.Equal(0, h.Captures);
        Assert.Empty(h.Work);
        Assert.Equal([false], h.Applied);
    }

    [Fact]
    public void An_auto_hidden_bar_keeps_checking_so_it_can_reappear()
    {
        using var h = new Harness();
        h.Current = Visible with { IsVisible = false, AutoHidden = true };
        h.Probe = (_, _) => false;
        h.Monitor.Update(); h.RunWorker(); h.RunUi();
        Assert.Equal([false], h.Applied);
    }

    [Theory]
    [InlineData("monitor")]
    [InlineData("setting")]
    [InlineData("user-hide")]
    [InlineData("plain")]
    [InlineData("units")]
    [InlineData("floating")]
    public void Completion_rechecks_current_ui_context_even_without_an_intervening_tick(string change)
    {
        using var h = new Harness();
        h.Monitor.Update(); h.RunWorker();
        h.Current = change switch
        {
            "monitor" => Visible with { Monitor = new(1920, 0, 4480, 1440) },
            "setting" => Visible with { Enabled = false },
            "user-hide" => Visible with { BarVisible = false },
            "plain" => Visible with { Plain = true },
            "units" => Visible with { MacPointsPerUnit = 0.5 },
            _ => Visible with { Floating = true },
        };
        h.RunUi();
        Assert.DoesNotContain(true, h.Applied);
        Assert.Contains(false, h.Applied);
        Assert.Equal(2, h.Captures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_target_changed_away_and_back_does_not_accept_the_old_result(bool monitorChanged)
    {
        using var h = new Harness();
        h.Monitor.Update(); h.RunWorker();
        h.Current = monitorChanged ? Visible with { Monitor = new(1920, 0, 4480, 1440) } : Visible with { Enabled = false };
        h.Monitor.Update();
        h.Current = Visible;
        h.Monitor.Update();
        Assert.Empty(h.Work);
        h.RunUi();
        Assert.DoesNotContain(true, h.Applied);
    }

    [Fact]
    public void A_monitor_change_clears_the_old_auto_hide_immediately()
    {
        using var h = new Harness();
        h.Current = Visible with { IsVisible = false, AutoHidden = true };
        h.Monitor.Update();
        h.Current = h.Current with { Monitor = new(1920, 0, 4480, 1440) };
        h.Monitor.Update();
        Assert.Equal([false], h.Applied);
        Assert.Single(h.Work);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stopped_monitor_does_not_read_ui_or_queue_work(bool cancel)
    {
        using var closing = new CancellationTokenSource();
        using var h = new Harness(closing: closing.Token);
        if (cancel) closing.Cancel(); else h.Monitor.Dispose();
        h.Monitor.Update();
        Assert.Equal(0, h.Captures);
        Assert.Empty(h.Work);
        Assert.Empty(h.Applied);
    }

    [Theory]
    [InlineData("dispose")]
    [InlineData("cancel")]
    [InlineData("disable")]
    public void Invalidated_queued_work_never_enters_native_code(string stop)
    {
        using var closing = new CancellationTokenSource();
        using var h = new Harness(closing: closing.Token);
        h.Monitor.Update();
        if (stop == "dispose") h.Monitor.Dispose();
        else if (stop == "cancel") closing.Cancel();
        else { h.Current = Visible with { Enabled = false }; h.Monitor.Update(); }
        h.RunWorker();
        Assert.Equal(0, h.Probes);
        Assert.Empty(h.Ui);
        Assert.False(h.Monitor.InFlight);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closing_during_native_work_drops_the_result_without_posting(bool cancel)
    {
        using var closing = new CancellationTokenSource();
        using var h = new Harness(closing: closing.Token);
        h.Probe = (_, _) => { if (cancel) closing.Cancel(); else h.Monitor.Dispose(); return true; };
        h.Monitor.Update(); h.RunWorker();
        Assert.Empty(h.Ui);
        Assert.Empty(h.Applied);
        Assert.False(h.Monitor.InFlight);
    }

    [Theory]
    [InlineData("dispose")]
    [InlineData("cancel")]
    [InlineData("closing-context")]
    public void Closing_after_posting_does_not_touch_a_dead_window(string stop)
    {
        using var closing = new CancellationTokenSource();
        using var h = new Harness(closing: closing.Token);
        h.Monitor.Update(); h.RunWorker();
        if (stop == "dispose") h.Monitor.Dispose();
        else if (stop == "cancel") closing.Cancel();
        else h.Current = Visible with { Closing = true };
        h.RunUi();
        Assert.Empty(h.Applied);
        Assert.False(h.Monitor.InFlight);
        Assert.Equal(stop == "closing-context" ? 2 : 1, h.Captures);
    }

    [Fact]
    public void Native_failure_is_unknown_shown_and_releases_the_slot()
    {
        using var h = new Harness();
        h.Probe = (_, _) => throw new InvalidOperationException("synthetic native failure, never log me");
        h.Monitor.Update(); h.RunWorker(); h.RunUi();
        Assert.Equal([false], h.Applied);
        Assert.False(h.Monitor.InFlight);
        h.Monitor.Update();
        Assert.Single(h.Work);
    }

    [Fact]
    public void A_rejected_worker_schedule_is_fail_open_and_releases_the_slot()
    {
        var applied = new List<bool>();
        using var monitor = new FullscreenMonitor(() => Visible, (_, _) => true, _ => { }, applied.Add,
            supported: true, queue: _ => throw new InvalidOperationException("synthetic queue rejection"));
        monitor.Update();
        Assert.False(monitor.InFlight);
        Assert.Equal([false], applied);
    }

    [Fact]
    public void A_rejected_dispatch_post_never_applies_visibility_from_the_worker()
    {
        var work = new Queue<Action>();
        var applied = new List<bool>();
        using var monitor = new FullscreenMonitor(() => Visible, (_, _) => true,
            _ => throw new InvalidOperationException("synthetic dispatcher shutdown"), applied.Add,
            supported: true, queue: work.Enqueue);
        monitor.Update(); work.Dequeue()();
        Assert.Empty(applied);
        Assert.False(monitor.InFlight);
        monitor.Update();
        Assert.Single(work);
    }

    [Fact]
    public void The_default_scheduler_runs_native_work_on_a_different_thread_and_stays_single_flight_while_blocked()
    {
        var uiThread = Environment.CurrentManagedThreadId;
        var nativeThread = 0;
        var probes = 0;
        var captures = new List<int>();
        var applied = new List<bool>();
        var ui = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var posted = new ManualResetEventSlim();
        using var monitor = new FullscreenMonitor(
            () => { captures.Add(Environment.CurrentManagedThreadId); return Visible; },
            (_, _) => { nativeThread = Environment.CurrentManagedThreadId; Interlocked.Increment(ref probes); entered.Set(); return release.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); },
            callback => { ui.Enqueue(callback); posted.Set(); }, applied.Add, supported: true);
        try
        {
            monitor.Update();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), "Synthetic worker never entered");
            for (var i = 0; i < 1000; i++) monitor.Update();
            Assert.Equal(1, Volatile.Read(ref probes));
            Assert.NotEqual(uiThread, nativeThread);
            Assert.Empty(applied);
        }
        finally { release.Set(); }
        Assert.True(posted.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), "Synthetic worker never posted completion");
        Assert.Single(ui);
        Assert.True(ui.TryDequeue(out var finish));
        finish();
        Assert.All(captures, thread => Assert.Equal(uiThread, thread));
        Assert.Equal([true], applied);
        Assert.False(monitor.InFlight);
    }

    [Theory]
    [InlineData(false, false, true, false, false, false, false)]
    [InlineData(false, true, true, false, false, false, true)]
    [InlineData(false, true, false, false, false, false, false)]
    [InlineData(true, false, true, false, true, true, false)]
    [InlineData(true, true, true, false, true, false, false)]
    [InlineData(true, true, false, false, false, false, false)]
    [InlineData(false, true, true, true, true, false, false)]
    public void Visibility_only_restores_a_previously_auto_hidden_and_user_enabled_bar(bool hide, bool previous,
        bool barVisible, bool closing, bool expectedState, bool expectedHide, bool expectedShow)
    {
        var result = FullscreenMonitor.Visibility(hide, previous, barVisible, closing);
        Assert.Equal(expectedState, result.AutoHidden);
        Assert.Equal(expectedHide, result.HideWindow);
        Assert.Equal(expectedShow, result.ShowWindow);
    }

    private sealed class Harness : IDisposable
    {
        internal FullscreenContext Current = Visible;
        internal readonly Queue<Action> Work = new(), Ui = new();
        internal readonly List<bool> Applied = [];
        internal int Probes, Captures;
        internal Func<Box, double, bool> Probe = (_, _) => true;
        internal FullscreenMonitor Monitor { get; }
        internal Harness(bool supported = true, CancellationToken closing = default)
        {
            Monitor = new(() => { Captures++; return Current; },
                (box, scale) => { Probes++; return Probe(box, scale); },
                Ui.Enqueue, Applied.Add, supported, closing, Work.Enqueue);
        }
        internal void RunWorker() => Work.Dequeue()();
        internal void RunUi() => Ui.Dequeue()();
        public void Dispose() => Monitor.Dispose();
    }
}
