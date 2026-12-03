using System.Text.Json;

namespace UsageBar.Core;

/// Looks whether a newer release exists (GitHub's public "latest release" answer for this project) so the settings window can offer it.
/// It only reads a version number: nothing about the PC, the user or the usage is sent, and nothing is downloaded or installed.
public static class UpdateCheck
{
    public const string LatestUrl = "https://api.github.com/repos/HusseinShukri/usage-bar/releases/latest";
    /// Where a click on the offer goes: the release page in the browser.
    public const string PageUrl = "https://github.com/HusseinShukri/usage-bar/releases/latest";
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);

    /// The version of the latest release ("0.3.0") when it is newer than `current`, else null. A draft, a pre-release, a tag that is
    /// not a version, or anything that is not that answer gives null.
    public static string? Newer(string? json, string current)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
            if (!root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String) return null;
            // A tag suffix also identifies a prerelease, even if the GitHub flag was omitted or set incorrectly.
            if (tag.GetString()?.Split('+')[0].Contains('-') == true) return null;
            return Parse(tag.GetString()) is { } latest && Parse(current) is { } have && latest > have ? latest.ToString(3) : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool Flag(JsonElement root, string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// "v0.2.1", "0.2.1" or "0.2.1+commit" as a three-part version.
    private static Version? Parse(string? text)
    {
        if (text is null) return null;
        text = text.Trim().TrimStart('v', 'V');
        var cut = text.IndexOfAny(['+', '-', ' ']); if (cut >= 0) text = text[..cut];
        return Version.TryParse(text, out var v) && v.Minor >= 0 ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : null;
    }

    /// Asks once. Any failure (offline, rate limit, a private or missing project) is simply "nothing newer".
    public static async Task<string?> CheckAsync(IUsageHttp http, string current, CancellationToken ct = default)
    {
        var result = await http.GetAsync(LatestUrl, new Dictionary<string, string> { ["User-Agent"] = "UsageBar/" + current, ["Accept"] = "application/vnd.github+json" }, ct).ConfigureAwait(false);
        return result.Status == 200 ? Newer(result.Body, current) : null;
    }
}
