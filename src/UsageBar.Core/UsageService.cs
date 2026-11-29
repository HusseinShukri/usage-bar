using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace UsageBar.Core;

public sealed record HttpResult(int Status, string? Body, TimeSpan? RetryAfter = null);

public interface IUsageHttp
{
    Task<HttpResult> GetAsync(string url, IReadOnlyDictionary<string, string> headers, CancellationToken ct);
}

public sealed class HttpUsageClient : IUsageHttp
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };

    public async Task<HttpResult> GetAsync(string url, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in headers) request.Headers.TryAddWithoutValidation(k, v);
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            var body = response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : null;
            return new HttpResult((int)response.StatusCode, body, RetryAfterOf(response.Headers.RetryAfter));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException) { return new HttpResult(0, null); }
    }

    private static TimeSpan? RetryAfterOf(RetryConditionHeaderValue? header)
    {
        if (header?.Delta is { } delta) return delta;
        if (header?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }
}

/// Reads the CLI logins (read only, never refreshed, never written) and asks the two usage endpoints.
/// Tokens only ever go into the Authorization header and are never logged or stored.
public sealed class UsageService(IUsageHttp http, string claudeCredentials, string codexCredentials, Func<DateTimeOffset>? clock = null)
{
    public const string ClaudeUrl = "https://api.anthropic.com/api/oauth/usage";
    public const string CodexUrl = "https://chatgpt.com/backend-api/wham/usage";
    public static readonly TimeSpan DefaultRetry = TimeSpan.FromSeconds(60), FirstRetry = TimeSpan.FromSeconds(15), MinRetry = TimeSpan.FromSeconds(15), MaxRetry = TimeSpan.FromMinutes(15), ManualGap = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(30);

    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.Now);
    private readonly Dictionary<string, Cooldown> _cooldowns = [];
    private sealed record Cooldown(DateTimeOffset Until, DateTimeOffset Since, string Message, int Failures);

    public static UsageService CreateDefault()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new UsageService(new HttpUsageClient(), Path.Combine(home, ".claude", ".credentials.json"), Path.Combine(home, ".codex", "auth.json"));
    }

    /// `force` is a manual refresh: it may skip a cooldown, but never sooner than a minute after the last failure.
    public async Task<IReadOnlyList<ProviderUsage>> FetchAllAsync(bool force = false, CancellationToken ct = default)
    {
        var claude = FetchClaudeAsync(force, ct);
        var codex = FetchCodexAsync(force, ct);
        return [await claude, await codex];
    }

    public async Task<ProviderUsage> FetchClaudeAsync(bool force = false, CancellationToken ct = default)
    {
        const string id = "claude", name = "Claude";
        var (token, expires) = ReadClaudeLogin(claudeCredentials);
        if (token is null) return ProviderUsage.Empty(id, name, ProviderStatus.NotInstalled);
        if (expires is { } at && at <= _now() + ExpirySkew) return ProviderUsage.Empty(id, name, ProviderStatus.TokenExpired, "Token expired");
        if (Blocked(id, name, force) is { } blocked) return blocked;
        var result = await http.GetAsync(ClaudeUrl, new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + token,
            ["anthropic-beta"] = "oauth-2025-04-20",
            ["User-Agent"] = "UsageBar/1.0",
        }, ct).ConfigureAwait(false);
        return Finish(id, name, result, UsageParsers.ParseClaude);
    }

    public async Task<ProviderUsage> FetchCodexAsync(bool force = false, CancellationToken ct = default)
    {
        const string id = "codex", name = "Codex";
        var (token, account) = ReadCodexLogin(codexCredentials);
        if (token is null) return ProviderUsage.Empty(id, name, ProviderStatus.NotInstalled);
        if (JwtExpiry(token) is { } at && at <= _now() + ExpirySkew) return ProviderUsage.Empty(id, name, ProviderStatus.TokenExpired, "Token expired");
        if (Blocked(id, name, force) is { } blocked) return blocked;
        var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token, ["User-Agent"] = "UsageBar/1.0" };
        if (!string.IsNullOrEmpty(account)) headers["ChatGPT-Account-Id"] = account;
        var result = await http.GetAsync(CodexUrl, headers, ct).ConfigureAwait(false);
        return Finish(id, name, result, UsageParsers.ParseCodex);
    }

    // ---- cooldown: after a failure, wait what the server asked (else 15 s once, then 1, 2, 4 ... minutes; at most 15 min) ----

    private ProviderUsage? Blocked(string id, string name, bool force)
    {
        lock (_cooldowns)
        {
            if (!_cooldowns.TryGetValue(id, out var c)) return null;
            var now = _now();
            if (now >= c.Until) return null;
            if (force && now - c.Since >= ManualGap) return null;
            return ProviderUsage.Empty(id, name, ProviderStatus.Offline, c.Message, c.Until - now);
        }
    }

    private ProviderUsage Finish(string id, string name, HttpResult result, Func<string, IReadOnlyList<UsageWindow>> parse)
    {
        var usage = ToUsage(id, name, result, parse);
        lock (_cooldowns)
        {
            if (usage.Status == ProviderStatus.Ok) _cooldowns.Remove(id);
            else if (usage.Status == ProviderStatus.Offline)
            {
                // The server's Retry-After wins. With a missing or zero value (Claude sends 0 while limited) the first failure is tried again
                // after 15 seconds, since most are a blip and a bar that just started should not sit empty for a minute; then 1, 2, 4, 8 ... minutes.
                var failures = _cooldowns.TryGetValue(id, out var previous) ? previous.Failures + 1 : 1;
                var asked = result.RetryAfter is { } ra && ra > TimeSpan.Zero ? ra : failures == 1 ? FirstRetry : DefaultRetry * Math.Pow(2, Math.Min(failures - 2, 10));
                var wait = Clamp(asked, MinRetry, MaxRetry);
                var now = _now();
                _cooldowns[id] = new Cooldown(now + wait, now, usage.Message, failures);
                usage = usage with { RetryIn = wait };
            }
        }
        return usage;
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max) => value < min ? min : value > max ? max : value;

    private ProviderUsage ToUsage(string id, string name, HttpResult result, Func<string, IReadOnlyList<UsageWindow>> parse)
    {
        if (result.Status is 401 or 403) return ProviderUsage.Empty(id, name, ProviderStatus.SignInNeeded, "Sign in again");
        if (result.Status != 200 || result.Body is null)
            return ProviderUsage.Empty(id, name, ProviderStatus.Offline, result.Status switch { 0 => "No connection", 429 => "Rate limited", _ => $"HTTP {result.Status}" });
        try
        {
            var windows = parse(result.Body);
            return windows.Count == 0
                ? ProviderUsage.Empty(id, name, ProviderStatus.Offline, "No limits in the response")
                : new ProviderUsage(id, name, windows, ProviderStatus.Ok, _now());
        }
        catch (JsonException) { return ProviderUsage.Empty(id, name, ProviderStatus.Offline, "Unreadable response"); }
    }

    // ---- credentials ----

    public static (string? Token, DateTimeOffset? ExpiresAt) ReadClaudeLogin(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var o)) return (null, null);
            var token = o.TryGetProperty("accessToken", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            DateTimeOffset? expires = o.TryGetProperty("expiresAt", out var e) && e.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeMilliseconds(e.GetInt64()) : null;
            return (token, expires);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return (null, null); }
    }

    public static (string? Token, string? AccountId) ReadCodexLogin(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("tokens", out var t) || t.ValueKind != JsonValueKind.Object) return (null, null);
            var token = t.TryGetProperty("access_token", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            var account = t.TryGetProperty("account_id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
            return (token, account);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return (null, null); }
    }

    /// The `exp` claim of a JWT, read without verifying it (only to skip a call that is sure to fail).
    public static DateTimeOffset? JwtExpiry(string jwt)
    {
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2) return null;
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            return doc.RootElement.TryGetProperty("exp", out var e) && e.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds(e.GetInt64()) : null;
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException) { return null; }
    }
}
