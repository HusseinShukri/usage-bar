using System.Text.Json;

namespace UsageBar.Core;

/// Reads only the small, owned status-line report. Each read is a complete replacement;
/// receipt time is never refreshed here, and presentation applies aging separately.
public static class ClaudeFeed
{
    public const string ReportFileName = "claude-usage.json";
    private const int MaxReportBytes = 4096;

    public static ProviderUsage Read(string directory, DateTimeOffset now)
    {
        try
        {
            using var file = new FileStream(Path.Combine(directory, ReportFileName), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > MaxReportBytes) return Unavailable();
            var bytes = new byte[MaxReportBytes + 1];
            var count = 0;
            while (count < bytes.Length)
            {
                var read = file.Read(bytes, count, bytes.Length - count);
                if (read == 0) break;
                count += read;
            }
            if (count > MaxReportBytes) return Unavailable();
            using var document = JsonDocument.Parse(bytes.AsMemory(0, count), new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (!IsReport(root) || !root.GetProperty("captured_at").TryGetDateTimeOffset(out var captured) || captured > now)
                return Unavailable();
            var windows = UsageParsers.ParseClaude(root);
            return new("claude", "Claude", windows,
                windows.Count > 0 ? ProviderStatus.Ok : ProviderStatus.Waiting, captured,
                windows.Count > 0 ? "" : "Waiting for usage");
        }
        catch (FileNotFoundException) { return Waiting(); }
        catch (DirectoryNotFoundException) { return Waiting(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return Unavailable();
        }
    }

    // Do not accept old endpoint caches, arbitrary labels or any other part of stdin as a report.
    private static bool IsReport(JsonElement root)
    {
        if (!Only(root, "captured_at", "rate_limits") ||
            !root.TryGetProperty("captured_at", out var captured) || captured.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("rate_limits", out var limits) || !Only(limits, "five_hour", "seven_day", "spend_limit")) return false;
        foreach (var window in limits.EnumerateObject())
        {
            var item = window.Value;
            if (!Only(item, "used_percentage", "resets_at") ||
                !item.TryGetProperty("used_percentage", out var value) || value.ValueKind != JsonValueKind.Number ||
                !value.TryGetDouble(out var used) || !double.IsFinite(used) || used is < 0 or > 100) return false;
            if (item.TryGetProperty("resets_at", out var reset) &&
                (reset.ValueKind != JsonValueKind.Number || !reset.TryGetInt64(out var seconds) || seconds is <= 0 or > 253402300799L)) return false;
        }
        return true;
    }

    private static bool Only(JsonElement value, params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return value.EnumerateObject().All(p => allowed.Contains(p.Name, StringComparer.Ordinal) && seen.Add(p.Name));
    }

    private static ProviderUsage Waiting() => ProviderUsage.Empty("claude", "Claude", ProviderStatus.Waiting, "Waiting for usage");
    private static ProviderUsage Unavailable() => ProviderUsage.Empty("claude", "Claude", ProviderStatus.Unavailable, "Usage report unavailable");
}
