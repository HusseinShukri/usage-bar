using System.Text.Json;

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
        var run = samples.Skip(start).Where(s => now - s.At <= Lookback).ToList();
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

/// Recent samples per provider window, kept on disk so the pace survives a restart.
public sealed class UsageHistory
{
    private static readonly TimeSpan Keep = TimeSpan.FromHours(8), MinGap = TimeSpan.FromMinutes(4);
    private readonly Dictionary<string, List<Sample>> _data = [];

    public static string Key(string provider, string window) => provider + "/" + window;

    public IReadOnlyList<Sample> Samples(string provider, string window) =>
        _data.TryGetValue(Key(provider, window), out var list) ? list : [];

    public void Add(IEnumerable<ProviderUsage> usage, DateTimeOffset now)
    {
        foreach (var u in usage.Where(u => u.Status == ProviderStatus.Ok))
            foreach (var w in u.Windows)
            {
                var list = _data.TryGetValue(Key(u.Id, w.Label), out var l) ? l : _data[Key(u.Id, w.Label)] = [];
                if (list.Count == 0 || now - list[^1].At >= MinGap || w.Used < list[^1].Used) list.Add(new Sample(now, w.Used));
                list.RemoveAll(s => now - s.At > Keep);
            }
    }

    public void Save(string path)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, JsonSerializer.Serialize(_data, HistoryJson.Default.DictionaryStringListSample)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static UsageHistory Load(string path)
    {
        var history = new UsageHistory();
        try
        {
            var data = JsonSerializer.Deserialize(File.ReadAllText(path), HistoryJson.Default.DictionaryStringListSample);
            if (data is not null) foreach (var (k, v) in data) history._data[k] = v;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return history;
    }
}
