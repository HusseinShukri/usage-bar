namespace UsageBar.Core;

public readonly record struct Sample(DateTimeOffset At, double Used);

/// "About when will this window run out at the current pace". Pure and deterministic.
public static class Forecast
{
    public static readonly TimeSpan MinSpan = TimeSpan.FromMinutes(10), Lookback = TimeSpan.FromHours(3);

    public static TimeSpan? TimeToLimit(IReadOnlyList<Sample> samples, DateTimeOffset now, DateTimeOffset? resetsAt)
    {
        if (samples.Count < 2) return null;
        // Only the latest run without a drop: a drop means the window reset.
        var start = samples.Count - 1;
        while (start > 0 && samples[start - 1].Used <= samples[start].Used) start--;
        var run = samples.Skip(start).Where(s => s.At <= now && now - s.At <= Lookback).ToList();
        if (run.Count < 2) return null;
        var first = run[0]; var last = run[^1];
        var span = last.At - first.At;
        if (span < MinSpan) return null;
        var perHour = (last.Used - first.Used) / span.TotalHours;
        if (perHour < 0.05) return null;
        var eta = TimeSpan.FromHours((100 - last.Used) / perHour) - (now - last.At);
        if (eta <= TimeSpan.Zero) return TimeSpan.Zero;
        if (eta > TimeSpan.FromHours(48)) return null;
        if (resetsAt is { } reset && now + eta > reset) return null; // it resets first
        return eta;
    }
}

/// Forecasts use only this process's observations for the same identified Codex account.
public sealed class UsageHistory
{
    private string? _scope;
    private readonly Dictionary<string, (DateTimeOffset? Reset, List<Sample> Samples)> _data = [];

    public IReadOnlyList<Sample> Samples(string window) => _data.TryGetValue(window, out var series) ? series.Samples : [];

    public void Clear() { _scope = null; _data.Clear(); }

    public void Observe(ProviderUsage usage, string? scope)
    {
        if (usage.Id != "codex") return;
        if (usage.Status != ProviderStatus.Ok || usage.FetchedAt is not { } at || !usage.HasData || string.IsNullOrEmpty(scope)) { Clear(); return; }
        if (scope != _scope) { Clear(); _scope = scope; }
        foreach (var key in _data.Keys.Where(k => !usage.Windows.Any(w => w.Id == k)).ToArray()) _data.Remove(key);
        foreach (var w in usage.Windows)
        {
            if (!_data.TryGetValue(w.Id, out var series) || series.Reset != w.ResetsAt) _data[w.Id] = series = (w.ResetsAt, []);
            var samples = series.Samples;
            if (samples.Count > 0 && at < samples[^1].At) samples.Clear(); // the wall clock moved backwards
            if (samples.Count > 0 && at == samples[^1].At) continue;
            samples.RemoveAll(s => at - s.At > Forecast.Lookback);
            if (samples.Count > 0 && w.Used < samples[^1].Used) samples.Clear();
            if (samples.Count == 0 || at - samples[^1].At >= TimeSpan.FromMinutes(4)) samples.Add(new(at, w.Used));
        }
    }
}
