using UsageBar.Core;

namespace UsageBar.Desktop;

internal readonly record struct FullscreenContext(bool Closing, bool Enabled, bool Plain, bool BarVisible,
    bool IsVisible, bool AutoHidden, Box Monitor, double MacPointsPerUnit = 1, bool Floating = false)
{
    internal bool Eligible => !Closing && Enabled && !Plain && BarVisible && (IsVisible || AutoHidden)
        && FullscreenRules.Plausible(Monitor) && double.IsFinite(MacPointsPerUnit) && MacPointsPerUnit > 0;

    // Our own Hide/Show changes visibility, not the requested native target.
    internal FullscreenContext Key => this with { IsVisible = IsVisible || AutoHidden, AutoHidden = false };
}

/// UI-owned single-flight coordinator. A hung native call keeps ONE worker/slot: no timeouts that spawn replacements,
/// no waiting workers per timer tick, and at most one posted completion. Native work never reads UI state.
internal sealed class FullscreenMonitor : IDisposable
{
    private readonly Func<FullscreenContext> _capture;
    private readonly Func<Box, double, bool> _probe;
    private readonly Action<Action> _post, _queue;
    private readonly Action<bool> _apply;
    private readonly bool _supported;
    private readonly CancellationToken _closing;
    private int _busy, _disposed;
    private FullscreenContext? _latest;
    private long _generation;

    internal FullscreenMonitor(Func<FullscreenContext> capture, Func<Box, double, bool> probe, Action<Action> post,
        Action<bool> apply, bool supported, CancellationToken closing = default, Action<Action>? queue = null)
    {
        _capture = capture; _probe = probe; _post = post; _apply = apply;
        _supported = supported;
        _closing = closing;
        _queue = queue ?? (static work => { _ = Task.Run(work); });
    }

    internal bool InFlight => Volatile.Read(ref _busy) != 0;
    private bool Stopped => Volatile.Read(ref _disposed) != 0 || _closing.IsCancellationRequested;

    internal void Update()
    {
        if (Stopped) return;
        if (!_supported) { _apply(false); return; }
        var context = _capture();
        if (context.Closing) { Dispose(); return; }
        var invalidated = Note(context);
        if (!context.Eligible) { if (!invalidated) _apply(false); return; }
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        var generation = _generation;
        try { _queue(() => Run(context, generation)); }
        catch (Exception)
        {
            Interlocked.Exchange(ref _busy, 0);
            if (!Stopped) _apply(false);    // scheduling failed on the UI thread; never log native exception text
        }
    }

    private void Run(FullscreenContext context, long generation)
    {
        if (Stopped || Interlocked.Read(ref _generation) != generation) { Interlocked.Exchange(ref _busy, 0); return; }
        bool hide;
        try { hide = _probe(context.Monitor, context.MacPointsPerUnit); }
        catch (Exception) { hide = false; }   // unknown means shown; exception details may carry native identifiers
        if (Stopped) { Interlocked.Exchange(ref _busy, 0); return; }
        try { _post(() => Complete(generation, hide)); }
        catch (Exception) { Interlocked.Exchange(ref _busy, 0); }   // shutdown/rejected post: no UI work on this worker
    }

    // UI thread only: a setting or monitor changed away and back still invalidates the outstanding result.
    private bool Note(FullscreenContext context)
    {
        var key = context.Key;
        if (_latest is { } previous && previous == key) return false;
        var invalidated = _latest.HasValue;
        _latest = key;
        Interlocked.Increment(ref _generation);
        if (invalidated) _apply(false);
        return invalidated;
    }

    private void Complete(long generation, bool hide)
    {
        try
        {
            if (Stopped) return;
            var context = _capture();
            if (context.Closing) { Dispose(); return; }
            var invalidated = Note(context);
            if (context.Eligible && _generation == generation) _apply(hide);
            else if (!invalidated) _apply(false);
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    /// A false/unknown result only restores a bar that WE hid; never overrides the user's visibility or shutdown.
    internal static (bool AutoHidden, bool HideWindow, bool ShowWindow) Visibility(bool hide, bool previous, bool barVisible, bool closing)
    {
        if (closing) return (previous, false, false);
        if (!barVisible) return (false, false, false);
        return (hide, hide && !previous, !hide && previous);
    }

    // Native Xlib calls cannot safely be cancelled; do not block the UI or queue another worker to replace one.
    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
}
