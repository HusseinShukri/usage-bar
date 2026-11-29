namespace UsageBar.Core;

/// Loading: just started, with nothing saved from an earlier run and the first answer not in yet. Never written to the cache.
public enum ProviderStatus { Ok, Stale, SignInNeeded, TokenExpired, Offline, NotInstalled, Loading }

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

    /// A window whose reset time has passed has provably reset, so show about 0% used instead of the old number.
    public UsageWindow AsOf(DateTimeOffset now) =>
        ResetsAt is { } reset && reset <= now && UsedPercent > 0 ? this with { UsedPercent = 0, ResetsAt = null, Approx = true } : this;
}

public sealed record ProviderUsage(string Id, string Name, IReadOnlyList<UsageWindow> Windows, ProviderStatus Status, DateTimeOffset? FetchedAt, string Message = "", TimeSpan? RetryIn = null)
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

    public ProviderUsage AsOf(DateTimeOffset now) => this with { Windows = Windows.Select(w => w.AsOf(now)).ToList() };

    public static ProviderUsage Empty(string id, string name, ProviderStatus status, string message = "", TimeSpan? retryIn = null) =>
        new(id, name, [], status, null, message, retryIn);

    /// A failed refresh keeps showing the last good numbers, marked Stale, with the reason kept.
    public static ProviderUsage Merge(ProviderUsage? previous, ProviderUsage fresh)
    {
        if (fresh.Status == ProviderStatus.Ok || previous is not { HasData: true }) return fresh;
        var reason = fresh.Message.Length > 0 ? fresh.Message : fresh.Status switch
        {
            ProviderStatus.TokenExpired => "Token expired",
            ProviderStatus.SignInNeeded => "Sign in again",
            _ => "Offline",
        };
        return previous with { Status = ProviderStatus.Stale, Message = reason, RetryIn = fresh.RetryIn };
    }
}
