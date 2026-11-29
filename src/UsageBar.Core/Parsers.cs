using System.Globalization;
using System.Text.Json;

namespace UsageBar.Core;

/// Turns the two usage endpoints' JSON into limits. Pure functions, covered by tests.
/// Both endpoints are undocumented and change without notice, so everything here is tolerant: a value of the wrong type or an unknown
/// shape is skipped, never thrown on, and the shapes that worked before keep working.
public static class UsageParsers
{
    private const int MaxLimits = 8;   // a guard against a response that lists far more than a bar can show

    public static IReadOnlyList<UsageWindow> ParseClaude(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return [];
        var result = new List<UsageWindow>();

        // Newer responses list every limit the plan has: {kind, group, percent (USED, 0 to 100), resets_at, scope, is_active}. Seen so far:
        // session/session (the 5-hour limit), weekly_all/weekly, and weekly_scoped/weekly with a model in `scope`.
        // `is_active` is NOT a filter: live, the real 5-hour limit has is_active false (it seems to mark the limit that binds right now).
        if (root.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
            foreach (var el in limits.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object || Number(el, "percent") is not { } used) continue;
                var group = Text(el, "group"); var kind = Text(el, "kind"); var scope = ScopeName(el);
                var (key, label) = group == "session" && scope is null ? ("session", "5h")
                    : group == "weekly" && scope is null && kind is null or "weekly_all" or "weekly" ? ("weekly", "Week")
                    : scope is not null ? (Slug(group ?? kind ?? "limit") + ":" + Slug(scope), Short(scope))
                    : (Slug(kind ?? group ?? "limit"), Short(Pretty(kind ?? group ?? "Limit")));
                Add(result, new UsageWindow(label, used, Time(el, "resets_at"), false, key));
            }

        // The older shape: one object per limit with `utilization` (USED). It is read as well, not instead: whatever the list did not give
        // (all of it when the list is missing or unusable, or just the 5-hour or weekly limit) is filled in from here under the SAME keys,
        // so a change in the list can never blank limits the response still carries, and preferences keep matching.
        foreach (var p in root.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Object || p.Name is "extra_usage" or "spend" || Number(p.Value, "utilization") is not { } used) continue;
            var (key, label) = p.Name switch
            {
                "five_hour" => ("session", "5h"),
                "seven_day" => ("weekly", "Week"),
                _ when p.Name.StartsWith("seven_day_", StringComparison.Ordinal) && p.Name.Length > 10 => ("weekly:" + Slug(p.Name[10..]), Short(Pretty(p.Name[10..]))),
                _ => (Slug(p.Name), Short(Pretty(p.Name))),
            };
            Add(result, new UsageWindow(label, used, Time(p.Value, "resets_at"), false, key));
        }

        // Pay-as-you-go spend beyond the plan, only when the account has it switched on and it has a limit to measure against.
        if (root.TryGetProperty("spend", out var spend) && spend.ValueKind == JsonValueKind.Object && Flag(spend, "enabled") && Number(spend, "percent") is { } spent)
            Add(result, new UsageWindow("Extra", spent, null, false, "spend", MoneyOf(spend)));
        else if (root.TryGetProperty("extra_usage", out var extra) && extra.ValueKind == JsonValueKind.Object && Flag(extra, "is_enabled") && Number(extra, "utilization") is { } extraUsed)
            Add(result, new UsageWindow("Extra", extraUsed, null, false, "spend"));

        return Ordered(result);
    }

    public static IReadOnlyList<UsageWindow> ParseCodex(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return [];
        var result = new List<UsageWindow>();
        if (root.TryGetProperty("rate_limit", out var limit)) AddCodexWindows(result, limit, null);
        if (root.TryGetProperty("code_review_rate_limit", out var review)) AddCodexWindows(result, review, "Review");
        return Ordered(result);
    }

    /// The two windows of one Codex rate limit. `prefix` names a second kind of limit (code review) so its windows do not collide with the main ones.
    private static void AddCodexWindows(List<UsageWindow> result, JsonElement limit, string? prefix)
    {
        if (limit.ValueKind != JsonValueKind.Object) return;
        foreach (var name in new[] { "primary_window", "secondary_window" })
        {
            if (!limit.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Object || Number(el, "used_percent") is not { } used) continue;
            var seconds = Number(el, "limit_window_seconds") is { } s ? (long)s : 0;
            DateTimeOffset? reset = Number(el, "reset_at") is { } r && r > 0 && r < 4e9 ? DateTimeOffset.FromUnixTimeSeconds((long)r) : null;
            var label = WindowLabel(seconds);
            var key = (prefix is null ? "" : Slug(prefix) + ":") + UsageWindow.KeyFor(label);
            if (result.Any(x => x.Id == key)) key += "#2";       // two windows of unknown length are still two limits
            Add(result, new UsageWindow(prefix is null ? label : Short(prefix), used, reset, false, key));
        }
    }

    public static string WindowLabel(long seconds)
    {
        if (seconds <= 0) return "Limit";
        if (seconds is > 4 * 3600 and <= 6 * 3600) return "5h";
        if (seconds >= 6 * 86400) return "Week";
        return seconds >= 86400 ? $"{seconds / 86400}d" : $"{seconds / 3600}h";
    }

    // ---- small tolerant readers ---------------------------------------------------------------------------------------

    /// Adds a limit unless one with the same key is already there (the first one wins) or the list is full. Percent is kept inside 0 to 100.
    private static void Add(List<UsageWindow> list, UsageWindow w)
    {
        if (list.Count >= MaxLimits || double.IsNaN(w.UsedPercent) || list.Any(x => x.Id == w.Id)) return;
        list.Add(w with { UsedPercent = Math.Clamp(w.UsedPercent, 0, 100) });
    }

    /// Shortest window first, then the weekly one, then limits for one model or surface by name, then anything else, spend last.
    private static List<UsageWindow> Ordered(List<UsageWindow> list) =>
        list.OrderBy(w => w.Id switch { "session" => 0, "weekly" => 1, "spend" => 4, _ => w.Id.Contains(':') ? 2 : 3 }).ThenBy(w => w.Label, StringComparer.OrdinalIgnoreCase).ToList();

    private static double? Number(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;

    private static string? Text(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static bool Flag(JsonElement el, string name) => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? Time(JsonElement el, string name) =>
        Text(el, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;

    /// What a limit is narrowed to: a model's name, or a surface.
    private static string? ScopeName(JsonElement limit)
    {
        if (!limit.TryGetProperty("scope", out var scope) || scope.ValueKind != JsonValueKind.Object) return null;
        foreach (var part in new[] { "model", "surface" })
        {
            if (!scope.TryGetProperty(part, out var v)) continue;
            if (v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s) return s;
            if (v.ValueKind == JsonValueKind.Object && (Text(v, "display_name") ?? Text(v, "name") ?? Text(v, "id")) is { } named) return named;
        }
        return null;
    }

    /// "12.40 of 50.00 USD" from {used:{amount_minor,exponent,currency}, limit:{...}}; null when either side is missing.
    private static string? MoneyOf(JsonElement spend)
    {
        static (double Value, string Currency)? Amount(JsonElement parent, string name)
        {
            if (!parent.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Object || Number(a, "amount_minor") is not { } minor) return null;
            var exponent = Number(a, "exponent") is { } e && e is >= 0 and <= 6 ? (int)e : 2;
            return (minor / Math.Pow(10, exponent), Text(a, "currency") ?? "");
        }
        if (Amount(spend, "used") is not { } used || Amount(spend, "limit") is not { } cap) return null;
        var sign = used.Currency == "USD" ? "$" : "";
        var unit = sign.Length == 0 && used.Currency.Length > 0 ? " " + used.Currency : "";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{used.Value:0.00} of {sign}{cap.Value:0.00}{unit}");
    }

    private static string Pretty(string name)
    {
        var s = name.Replace('_', ' ').Trim();
        return s.Length == 0 ? "Limit" : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// A label short enough for the small view and the label column: the first word, at most 7 characters.
    private static string Short(string label)
    {
        var word = label.Trim().Split(' ', 2)[0];
        return word.Length == 0 ? "Limit" : word.Length <= 7 ? word : word[..7];
    }

    /// The form used inside keys: trimmed and lower-case, so the list and the old shape name the same limit the same way.
    private static string Slug(string name) => name.Trim().ToLowerInvariant();
}
