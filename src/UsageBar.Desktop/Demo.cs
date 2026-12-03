using UsageBar.Core;

namespace UsageBar.Desktop;

/// The sample readings of `--demo` and `--snapshot`, the same as the Windows app's (BarWindow.DemoData).
internal static class Demo
{
    internal static IReadOnlyList<ProviderUsage> Data(string variant = "ok")
    {
        var now = DateTimeOffset.Now;
        var claude = new ProviderUsage("claude", "Claude", [new UsageWindow("5h", 27, now.AddHours(2.2)), new UsageWindow("Week", 48, now.AddHours(40))], ProviderStatus.Ok, now.AddMinutes(-25));
        var codex = new ProviderUsage("codex", "Codex", [new UsageWindow("Week", 79, now.AddHours(100))], ProviderStatus.Ok, now);
        return variant switch
        {
            "rate" => [claude with { Status = ProviderStatus.Stale, Message = "Rate limited" }, codex],
            "expired" => [claude with { Status = ProviderStatus.Stale, Message = "Token expired" }, ProviderUsage.Empty("codex", "Codex", ProviderStatus.TokenExpired, "Token expired")],
            "low" => [claude with { Windows = [new UsageWindow("5h", 93, now.AddMinutes(48)), new UsageWindow("Week", 48, now.AddHours(40))] }, codex],
            // more limits per provider, and one provider alone (for layout checks)
            "limits" => [claude with { FetchedAt = now, Windows = [.. claude.Windows, new UsageWindow("Fable", 91, now.AddHours(40), false, "weekly:fable")] }, codex with { Windows = [new UsageWindow("5h", 40, now.AddHours(3)), .. codex.Windows] }],
            "worst" => [claude with { FetchedAt = now, Windows = [new UsageWindow("5h", 0, now.AddHours(2), true), new UsageWindow("Review", 0, now.AddHours(40), true, "review:weekly"), new UsageWindow("Sonnet", 100, now.AddHours(40), false, "weekly:sonnet")] }, codex],
            "lowlimits" => [claude with { FetchedAt = now, Windows = [new UsageWindow("5h", 93, now.AddMinutes(48)), new UsageWindow("Week", 48, now.AddHours(40)), new UsageWindow("Fable", 30, now.AddHours(40), false, "weekly:fable")] }, codex with { Windows = [new UsageWindow("Week", 96, now.AddHours(100))] }],
            "three1" => [claude with { FetchedAt = now, Windows = [.. claude.Windows, new UsageWindow("Fable", 31, now.AddHours(40), false, "weekly:fable")] }, codex],
            "solo" => [claude with { FetchedAt = now }, ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)],

            // a first run, nothing saved: before the first answer, with both logins expired, and with Claude refusing the first request
            "starting" => [.. ProviderView.Starting()],
            "firstexpired" => [ProviderUsage.Empty("claude", "Claude", ProviderStatus.TokenExpired, "Token expired"), ProviderUsage.Empty("codex", "Codex", ProviderStatus.TokenExpired, "Token expired")],
            "firstlimited" => [ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "Rate limited"), codex],
            // the 5-hour limit has just reset: nothing used, and no countdown until it is used again
            "fresh" => [claude with { FetchedAt = now, Windows = [new UsageWindow("5h", 0, null), new UsageWindow("Week", 76, now.AddHours(69)), new UsageWindow("Fable", 29, now.AddHours(69), false, "weekly:fable")] }, codex],
            "waiting" => [ProviderUsage.Empty("claude", "Claude", ProviderStatus.Waiting), ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)],
            "nofeed" => [claude, ProviderUsage.Empty("codex", "Codex", ProviderStatus.Unavailable)],
            "feedstale" => [claude with { Status = ProviderStatus.Stale }, codex],
            "zeroleft" => [ProviderUsage.Empty("claude", "Claude", ProviderStatus.Waiting), codex with { Windows = [new("5h", 100, now.AddHours(2))] }],
            "nologin" => [ProviderUsage.Empty("claude", "Claude", ProviderStatus.NotInstalled), ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)],
            "onelogin" => [claude with { FetchedAt = now }, ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)],
            "solo3" => [claude with { FetchedAt = now, Windows = [.. claude.Windows, new UsageWindow("Fable", 91, now.AddHours(40), false, "weekly:fable")] }, ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)],
            _ => [claude with { FetchedAt = now }, codex],
        };
    }
}
