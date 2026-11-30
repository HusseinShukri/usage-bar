namespace UsageBar.Core;

public static class Format
{
    public static string Duration(TimeSpan span)
    {
        if (span <= TimeSpan.Zero) return "now";
        if (span.TotalDays >= 1) return $"{(int)span.TotalDays}d {span.Hours}h";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours}h {span.Minutes}m";
        if (span.TotalMinutes >= 1) return $"{(int)span.TotalMinutes}m";
        return "<1m";
    }

    public static string Percent(double value, bool approx = false) => $"{(approx ? "≈" : "")}{Math.Round(value):0}%";

    /// The big number of a window row: "97%". The caption ("left" or "used") is drawn separately, smaller.
    public static string Value(UsageWindow window, bool showRemaining) => Percent(showRemaining ? window.Remaining : window.Used, window.Approx);

    public static string Caption(bool showRemaining) => showRemaining ? "left" : "used";

    /// The pace warning, shown only when a window would run dry before it resets: "Runs out in 1d 1h".
    public static string Forecast(TimeSpan untilEmpty) => untilEmpty <= TimeSpan.Zero ? "Out now" : $"Runs out in {Duration(untilEmpty)}";

    /// The time until a limit resets. A limit with nothing used and no reset time has no countdown yet: the provider starts one with
    /// the first use (Claude's 5-hour limit after it has reset). That is said, instead of leaving the place empty as if something broke.
    public const string NotStarted = "waiting";      // short: it must fit the reset column ("not started" pushed the word after the number out)
    public static string Reset(UsageWindow window, DateTimeOffset now) =>
        window.ResetsAt is { } at ? Duration(at - now) : window.Id != "spend" && window.Used < 0.5 ? NotStarted : "";

    /// A short reason, never a sentence.
    public static string Reason(ProviderUsage usage) => usage.Message switch
    {
        "Rate limited" => "Rate limited",
        "Token expired" => "Token expired",
        "Sign in again" => "Sign in needed",
        _ => "Offline",
    };

    public static string Hint(ProviderUsage usage) => usage.Id == "codex" ? "Run codex" : "Run claude";

    /// Show why a provider has no numbers even when the bar is closed; use a dash when it has no login.
    public static string NoData(ProviderUsage usage) => usage.Status switch
    {
        ProviderStatus.Loading => "Loading",
        ProviderStatus.Waiting => "Waiting",
        ProviderStatus.Unavailable => "No feed",
        ProviderStatus.TokenExpired or ProviderStatus.SignInNeeded => "Sign in",
        ProviderStatus.Offline => usage.Message == "Rate limited" ? "Waiting" : "Offline",
        _ => "-",
    };

    /// What to show under a provider when it is not simply fine: an amber headline and an optional dim hint. Both empty when Ok.
    public static (string Headline, string Hint) Status(ProviderUsage usage)
    {
        var at = usage.FetchedAt is { } t ? t.ToLocalTime().ToString("HH:mm") : "";
        var needsAction = usage.Message is "Token expired" or "Sign in again" || usage.Status is ProviderStatus.TokenExpired or ProviderStatus.SignInNeeded;
        return usage.Status switch
        {
            ProviderStatus.Ok => ("", ""),
            ProviderStatus.Waiting => ("Waiting for usage", usage.Id == "claude" ? "Claude Code feed" : "Codex CLI feed"),
            ProviderStatus.Unavailable => ("Feed unavailable", usage.Id == "claude" ? "Check status line" : "Check Codex CLI"),
            ProviderStatus.Stale when usage.Message.Length == 0 => ("Last reported", at),
            ProviderStatus.TokenExpired => ("Token expired", Hint(usage)),
            ProviderStatus.SignInNeeded => ("Sign in needed", Hint(usage)),
            ProviderStatus.NotInstalled => ("Not signed in", Hint(usage)),
            ProviderStatus.Offline => (Reason(usage), "Trying again"),
            ProviderStatus.Loading => ("Loading", ""),
            _ => (at.Length > 0 ? $"{Reason(usage)} · {at}" : Reason(usage), needsAction ? Hint(usage) : ""),
        };
    }
}
