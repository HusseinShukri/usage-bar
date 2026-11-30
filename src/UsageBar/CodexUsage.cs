using System.Text;
using System.Text.Json;
using UsageBar.Core;

namespace UsageBar;

/// Read-only Codex app-server transport. No auth files, model/thread RPCs, raw
/// diagnostics, persistent state, or executable discovery. The caller opts in to
/// one native binary and supplies an existing, neutral local working directory.
internal static class CodexUsage
{
    private const int MaxLineBytes = 64 * 1024, MaxOutputBytes = 256 * 1024, MaxLines = 64, MaxErrorBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 32 };

    internal static async Task<(ProviderUsage Usage, string? AccountScope)> ReadAsync(string? executable, string workingDirectory, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(executable)) return Empty(ProviderStatus.Waiting);
        var result = Empty(ProviderStatus.Unavailable);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromSeconds(10));
        OwnedCliProcess? child = null;
        Task<bool>? errors = null;
        CancellationTokenRegistration cancellation = default;
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows() || !LocalPath(executable, directory: false) || !LocalPath(workingDirectory, directory: true)) return result;
            child = OwnedCliProcess.Start(executable, workingDirectory, lifetime.Token);
            cancellation = lifetime.Token.UnsafeRegister(static state => ((OwnedCliProcess)state!).Abort(), child);
            errors = DrainErrorsAsync(child.Error, lifetime);
            result = await ReadProtocolAsync(child, lifetime.Token).ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
        }
        catch
        {
            // Never surface exception text, paths, stderr, peer messages or account
            // details. Cancellation, timeout and all malformed/unsupported replies
            // are unavailable, never evidence of logout.
            result = Empty(ProviderStatus.Unavailable);
        }
        finally
        {
            lifetime.Cancel();
            if (child is not null && !child.Stop()) result = Empty(ProviderStatus.Unavailable);
            cancellation.Dispose();
            if (errors is not null && !await errors.ConfigureAwait(false)) result = Empty(ProviderStatus.Unavailable);
        }
        return ct.IsCancellationRequested ? Empty(ProviderStatus.Unavailable) : result;
    }

    private static async Task<(ProviderUsage Usage, string? AccountScope)> ReadProtocolAsync(OwnedCliProcess child, CancellationToken ct)
    {
        var reader = new BoundedLines(child.Output);
        await SendAsync(child.Input, """{"id":1,"method":"initialize","params":{"clientInfo":{"name":"usagebar","version":"0.2.2"},"capabilities":{"experimentalApi":false}}}""", ct).ConfigureAwait(false);
        using (var initialized = await ResponseAsync(reader, 1, ct).ConfigureAwait(false)) { }
        await SendAsync(child.Input, """{"method":"initialized"}""", ct).ConfigureAwait(false);
        await SendAsync(child.Input, """{"id":2,"method":"account/read","params":{"refreshToken":false}}""", ct).ConfigureAwait(false);
        using (var account = await ResponseAsync(reader, 2, ct).ConfigureAwait(false))
        {
            var value = account.RootElement.GetProperty("result");
            if (!value.TryGetProperty("account", out var identity) || !value.TryGetProperty("requiresOpenaiAuth", out var required) ||
                required.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid();
            if (identity.ValueKind == JsonValueKind.Null)
                return Empty(required.ValueKind == JsonValueKind.True ? ProviderStatus.NotInstalled : ProviderStatus.Unavailable);
            if (identity.ValueKind != JsonValueKind.Object || !identity.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String || type.GetString() != "chatgpt") return Empty(ProviderStatus.Unavailable);
        }
        await SendAsync(child.Input, """{"id":3,"method":"account/rateLimits/read","params":{}}""", ct).ConfigureAwait(false);
        using var limits = await ResponseAsync(reader, 3, ct).ConfigureAwait(false);
        var snapshot = limits.RootElement.GetProperty("result");
        ValidateLimits(snapshot);
        string? scope = null;
        if (snapshot.TryGetProperty("accountId", out var id) && id.ValueKind != JsonValueKind.Null)
        {
            if (id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 256 } text ||
                string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl)) throw Invalid();
            scope = text; // Transient separation only. Never persist/log this tuple member.
        }
        var windows = UsageParsers.ParseCodex(snapshot);
        if (windows.Count == 0) return Empty(ProviderStatus.Waiting);
        ct.ThrowIfCancellationRequested();
        return (new ProviderUsage("codex", "Codex", windows.ToArray(), ProviderStatus.Ok, DateTimeOffset.UtcNow), scope);
    }

    private static (ProviderUsage Usage, string? AccountScope) Empty(ProviderStatus status) =>
        (ProviderUsage.Empty("codex", "Codex", status), null);

    // Validate the transport's documented data envelope before projection. A
    // tolerant projection that skips one broken window must not turn a malformed
    // RPC result into an apparently successful partial (or empty) snapshot.
    private static void ValidateLimits(JsonElement result)
    {
        var hasBucket = result.TryGetProperty("rateLimits", out var bucket);
        var hasMap = result.TryGetProperty("rateLimitsByLimitId", out var map);
        if (!hasBucket && (!hasMap || map.ValueKind != JsonValueKind.Object)) throw Invalid();
        if (hasBucket) ValidateBucket(bucket);
        if (!hasMap || map.ValueKind == JsonValueKind.Null) return;
        if (map.ValueKind != JsonValueKind.Object) throw Invalid();
        foreach (var entry in map.EnumerateObject()) ValidateBucket(entry.Value);
    }

    private static void ValidateBucket(JsonElement bucket)
    {
        if (bucket.ValueKind != JsonValueKind.Object) throw Invalid();
        if (bucket.TryGetProperty("limitId", out var id) && id.ValueKind is not (JsonValueKind.Null or JsonValueKind.String)) throw Invalid();
        foreach (var field in new[] { "primary", "secondary" })
        {
            if (!bucket.TryGetProperty(field, out var window) || window.ValueKind == JsonValueKind.Null) continue;
            if (window.ValueKind != JsonValueKind.Object || !window.TryGetProperty("usedPercent", out var percent) ||
                percent.ValueKind != JsonValueKind.Number || !percent.TryGetDouble(out var used) || !double.IsFinite(used) || used is < 0 or > 100) throw Invalid();
            if (window.TryGetProperty("windowDurationMins", out var duration) && duration.ValueKind != JsonValueKind.Null &&
                (duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out var minutes) || minutes <= 0)) throw Invalid();
            if (window.TryGetProperty("resetsAt", out var reset) && reset.ValueKind != JsonValueKind.Null &&
                (reset.ValueKind != JsonValueKind.Number || !reset.TryGetInt64(out var seconds) || seconds is <= 0 or > 253402300799L)) throw Invalid();
        }
    }

    private static async Task SendAsync(Stream input, string message, CancellationToken ct)
    {
        // Only fixed program-owned requests reach this method.
        await input.WriteAsync(StrictUtf8.GetBytes(message + "\n"), ct).ConfigureAwait(false);
        await input.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<JsonDocument> ResponseAsync(BoundedLines reader, int expectedId, CancellationToken ct)
    {
        while (true)
        {
            var line = await reader.ReadAsync(ct).ConfigureAwait(false);
            if (line.Length == 0) continue;
            _ = StrictUtf8.GetCharCount(line.Span); // Validate even ignored string fields.
            var doc = JsonDocument.Parse(line, JsonOptions);
            try
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !UniqueProperties(root)) throw Invalid();
                if (root.TryGetProperty("jsonrpc", out var version) && (version.ValueKind != JsonValueKind.String || version.GetString() != "2.0")) throw Invalid();
                if (root.TryGetProperty("method", out var method))
                {
                    // Ignore bounded notifications. A server request is never executed
                    // or acknowledged; it is outside this read-only protocol.
                    if (method.ValueKind != JsonValueKind.String || root.TryGetProperty("id", out _)) throw Invalid();
                    doc.Dispose();
                    continue;
                }
                if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var number) || number != expectedId ||
                    root.TryGetProperty("error", out _) || !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) throw Invalid();
                return doc;
            }
            catch { doc.Dispose(); throw; }
        }
    }

    private static bool UniqueProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in value.EnumerateObject())
                if (!names.Add(field.Name) || !UniqueProperties(field.Value)) return false;
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) if (!UniqueProperties(item)) return false;
        return true;
    }

    private static async Task<bool> DrainErrorsAsync(Stream error, CancellationTokenSource lifetime)
    {
        try
        {
            var buffer = new byte[2048];
            var total = 0;
            while (true)
            {
                var size = await error.ReadAsync(buffer, lifetime.Token).ConfigureAwait(false);
                if (size == 0) return true;
                total += size;
                if (total <= MaxErrorBytes) continue;
                lifetime.Cancel();
                return false;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return true; }
        catch { lifetime.Cancel(); return false; }
    }

    private static bool LocalPath(string path, bool directory)
    {
        // Drive-qualified DOS paths only: reject UNC/device paths, mapped network
        // drives, relative/current-directory lookup, ADS, quotes and reparse hops.
        if (path.Length is < 3 or > 32700 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
            path.AsSpan(2).IndexOfAny(':', '"', '\0') >= 0 || !Path.IsPathFullyQualified(path)) return false;
        var full = Path.GetFullPath(path);
        if (!string.Equals(full, path.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)) return false;
        if (!directory && !string.Equals(Path.GetFileName(full), "codex.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var root = Path.GetPathRoot(full)!;
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)) return false;
        var ancestors = new Stack<string>();
        for (var ancestor = full; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor)) ancestors.Push(ancestor);
        while (ancestors.TryPop(out var item))
        {
            // Check root-to-leaf: never traverse a reparse parent (which could
            // redirect an otherwise local DOS path to a remote share).
            var flags = File.GetAttributes(item);
            if ((flags & FileAttributes.ReparsePoint) != 0) return false;
            var leaf = Path.GetFileName(item);
            if (leaf.EndsWith('.') || leaf.EndsWith(' ')) return false;
            if (item == full && ((flags & FileAttributes.Directory) != 0) != directory) return false;
        }
        return true;
    }

    private static InvalidDataException Invalid() => new("Invalid usage response.");

    private sealed class BoundedLines(Stream stream)
    {
        private readonly byte[] _buffer = new byte[4096], _line = new byte[MaxLineBytes];
        private int _start, _end, _total, _lines;

        internal async Task<ReadOnlyMemory<byte>> ReadAsync(CancellationToken ct)
        {
            if (++_lines > MaxLines) throw Invalid();
            var length = 0;
            while (true)
            {
                if (_start == _end)
                {
                    _end = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
                    _start = 0;
                    _total += _end;
                    if (_end == 0 || _total > MaxOutputBytes) throw Invalid();
                }
                var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
                var size = (newline < 0 ? _end : newline) - _start;
                if (length + size > MaxLineBytes) throw Invalid();
                _buffer.AsMemory(_start, size).CopyTo(_line.AsMemory(length));
                length += size;
                _start += size;
                if (newline < 0) continue;
                _start++;
                if (length > 0 && _line[length - 1] == '\r') length--;
                return _line.AsMemory(0, length);
            }
        }
    }
}
