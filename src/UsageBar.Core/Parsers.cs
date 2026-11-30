using System.Text.Json;

namespace UsageBar.Core;

/// The documented CLI quota fields only. Unrelated fields never become meter windows.
public static class UsageParsers
{
    public static IReadOnlyList<UsageWindow> ParseClaude(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return [];
        var result = new List<UsageWindow>();

        if (root.TryGetProperty("rate_limits", out var reported))
        {
            if (reported.ValueKind != JsonValueKind.Object) return result;
            void Window(string field, string label, string key)
            {
                if (!reported.TryGetProperty(field, out var item) || item.ValueKind != JsonValueKind.Object ||
                    Number(item, "used_percentage") is not { } used || !double.IsFinite(used) || used < 0 || used > 100 && key != "spend") return;
                DateTimeOffset? reset = item.TryGetProperty("resets_at", out var t) && t.ValueKind == JsonValueKind.Number &&
                    t.TryGetInt64(out var seconds) && seconds is > 0 and <= 253402300799L ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
                result.Add(new UsageWindow(label, Math.Min(used, 100), reset, Key: key));
            }
            Window("five_hour", "5h", "session");
            Window("seven_day", "Week", "weekly");
            Window("spend_limit", "Extra", "spend");
            return result;
        }

        return result;
    }

    public static IReadOnlyList<UsageWindow> ParseCodex(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return [];
        var result = new List<UsageWindow>();
        if (root.TryGetProperty("rateLimits", out var bucket) || root.TryGetProperty("rateLimitsByLimitId", out _))
        {
            if (root.TryGetProperty("rateLimitsByLimitId", out var map) && map.ValueKind == JsonValueKind.Object && map.EnumerateObject().MoveNext() && !map.TryGetProperty("codex", out bucket)) return result;
            if (map.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object)) return result;
            if (bucket.ValueKind != JsonValueKind.Object || (bucket.TryGetProperty("limitId", out var id) && id.ValueKind != JsonValueKind.Null &&
                (id.ValueKind != JsonValueKind.String || !id.ValueEquals("codex")))) return result;
            foreach (var field in new[] { "primary", "secondary" })
            {
                if (!bucket.TryGetProperty(field, out var item) || item.ValueKind != JsonValueKind.Object ||
                    Number(item, "usedPercent") is not { } used || !double.IsFinite(used) || used is < 0 or > 100) continue;
                var minutes = item.TryGetProperty("windowDurationMins", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out var duration) && duration > 0 ? duration : 0;
                var label = minutes is > 0 and < 60 ? $"{minutes}m" : WindowLabel(minutes * 60L);
                var key = UsageWindow.KeyFor(label);
                if (result.Any(w => w.Id == key)) key += "#2";
                DateTimeOffset? reset = item.TryGetProperty("resetsAt", out var t) && t.ValueKind == JsonValueKind.Number &&
                    t.TryGetInt64(out var seconds) && seconds is > 0 and <= 253402300799L ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
                result.Add(new UsageWindow(label, used, reset, Key: key));
            }
            return result.OrderBy(w => w.Id switch { "session" => 0, "weekly" => 1, _ => 2 }).ToList();
        }
        return result;
    }

    public static string WindowLabel(long seconds)
    {
        if (seconds <= 0) return "Limit";
        if (seconds == 7 * 86400) return "Week";
        if (seconds % 86400 == 0) return $"{seconds / 86400}d";
        return seconds % 3600 == 0 ? $"{seconds / 3600}h" : $"{seconds / 60}m";
    }

    private static double? Number(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;

}
