namespace UsageBar.Core;

/// A missing usage report (Waiting) says nothing about whether the CLI is signed in.
public enum ProviderStatus { Ok, Stale, SignInNeeded, TokenExpired, Offline, NotInstalled, Loading, Waiting, Unavailable }

/// One limit of a provider, for example the 5-hour limit, the weekly limit, a weekly limit for one model, or pay-as-you-go spend.
/// `Key` is a stable name for the limit ("session", "weekly", "weekly:Opus", "spend") that preferences refer to; the label is only for display.
/// `Detail` is an optional short text shown with it, such as "$12.40 of $50".
public sealed record UsageWindow(string Label, double UsedPercent, DateTimeOffset? ResetsAt, bool Approx = false, string? Key = null, string? Detail = null)
{
    /// The stable name. Entries saved before `Key` existed have none, so it is worked out from the label.
    [System.Text.Json.Serialization.JsonIgnore] public string Id => string.IsNullOrEmpty(Key) ? KeyFor(Label) : Key;
    public static string KeyFor(string? label) => label switch { "5h" => "session", "Week" => "weekly", null or "" => "limit", _ => label.ToLowerInvariant() };

    public double Used => Math.Clamp(UsedPercent, 0, 100);
    public double Remaining => Math.Clamp(100 - UsedPercent, 0, 100);


}

public sealed record ProviderUsage(string Id, string Name, IReadOnlyList<UsageWindow> Windows, ProviderStatus Status, DateTimeOffset? FetchedAt, string Message = "")
{
    public bool HasData => Windows.Count > 0;

    /// The limits chosen for the small view, by key (set by ProviderView.Select from the user's preferences). Null: all of them.
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string>? SmallKeys { get; init; }

    /// The colour of each limit by key, 0xRRGGBB (set by ProviderView.Select). Null: the provider's own colour.
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyDictionary<string, int>? Tints { get; init; }

    /// The limits the small view shows. Never empty while the provider has any limit.
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<UsageWindow> Shown
    {
        get
        {
            if (SmallKeys is null) return Windows;
            var picked = SmallKeys.Select(k => Windows.FirstOrDefault(w => w.Id == k)).OfType<UsageWindow>().ToList();   // in ring order, inner first
            return picked.Count > 0 ? picked : Windows;
        }
    }

    /// The limits switched off for this provider, by key (set by ProviderView.Select). Null: none.
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string>? HiddenKeys { get; init; }

    /// The limits the open view lists: the ones on the rings first, in ring order (so a line keeps its limit when the bar opens), then
    /// any other that is switched on but found no ring (there are three rings at most). A limit that is switched off is not listed
    /// either: what is deselected is gone from both views.
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<UsageWindow> Listed
    {
        get
        {
            var shown = Shown; if (shown.Count == Windows.Count) return shown;
            return [.. shown, .. Windows.Where(w => !shown.Contains(w) && HiddenKeys?.Contains(w.Id) != true)];
        }
    }

    /// The most constrained of the shown limits (least remaining). The ring, the tray icon, the drop and the forecast all use this one,
    /// so they always agree. Pay-as-you-go spend only counts when nothing else is shown.
    [System.Text.Json.Serialization.JsonIgnore]
    public UsageWindow? Primary
    {
        get
        {
            var pool = Shown; if (pool.Count == 0) return null;
            var plan = pool.Where(w => w.Id != "spend").ToList();
            return (plan.Count > 0 ? plan : pool).MinBy(w => w.Remaining);
        }
    }

    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(15), KeepFor = TimeSpan.FromHours(1);

    /// Only a producer can confirm a new window. Never refill a gauge because its countdown ended.
    public ProviderUsage AsOf(DateTimeOffset now)
    {
        if (Status is not (ProviderStatus.Ok or ProviderStatus.Stale)) return this;
        if (FetchedAt is not { } at || at > now || now - at >= KeepFor) return Empty(Id, Name, ProviderStatus.Waiting);
        var windows = Windows.Any(w => w.ResetsAt <= now) ? Windows.Where(w => w.ResetsAt is null || w.ResetsAt > now).ToList() : Windows;
        if (windows.Count == 0) return Empty(Id, Name, ProviderStatus.Waiting);
        var status = now - at >= FreshFor ? ProviderStatus.Stale : Status;
        return status == Status && ReferenceEquals(windows, Windows) ? this : this with { Windows = windows, Status = status };
    }

    public static ProviderUsage Empty(string id, string name, ProviderStatus status, string message = "") =>
        new(id, name, [], status, null, message);
}
