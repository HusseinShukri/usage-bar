using System.Diagnostics;
using System.Text;
using System.Text.Json;
using UsageBar.Core;

namespace UsageBar.Desktop;

/// Read-only Codex app-server transport for macOS and Linux. The protocol part is the Windows reader's (CodexUsage.cs), unchanged:
/// initialize, account/read without token refresh, then account/rateLimits/read for a ChatGPT account. No auth files, model or
/// thread requests, raw diagnostics, persistent state or PATH search. The user picks one executable; it runs without a shell.
internal static class CodexReader
{
    private const int MaxLineBytes = 64 * 1024, MaxOutputBytes = 256 * 1024, MaxLines = 64, MaxErrorBytes = 64 * 1024;
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 32 };

    /// One reading. Clean: every process of the run is confirmed gone (the root was reaped and nothing still holds its error
    /// pipe, which every descendant inherits unless it closed it). Not clean is always unavailable.
    internal readonly record struct Run(ProviderUsage Usage, string? AccountScope, bool Clean);

    internal static async Task<(ProviderUsage Usage, string? AccountScope)> ReadAsync(string? executable, string workingDirectory, CancellationToken ct)
    {
        var run = await ReadCheckedAsync(executable, workingDirectory, ct).ConfigureAwait(false);
        return (run.Usage, run.AccountScope);
    }

    internal static async Task<Run> ReadCheckedAsync(string? executable, string workingDirectory, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(executable)) { var (u, s) = Empty(ProviderStatus.Waiting); return new(u, s, true); }
        var clean = true;
        var result = Empty(ProviderStatus.Unavailable);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(Deadline);
        CliChild? child = null;
        Task<bool>? errors = null;
        CancellationTokenRegistration cancellation = default;
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if (!CodexPath.IsAcceptable(executable) || !Directory.Exists(workingDirectory)) return new(result.Usage, null, true);
            child = CliChild.Start(executable, workingDirectory);
            cancellation = lifetime.Token.UnsafeRegister(static state => ((CliChild)state!).Abort(), child);
            errors = DrainErrorsAsync(child.Error, lifetime);
            // A pipe kept open by a process that escaped the kill must not hold the bar's answer past the deadline: the
            // protocol task is abandoned then (it finishes when that pipe closes) and the reading counts as unavailable.
            var protocol = ReadProtocolAsync(child, lifetime.Token);
            if (await Task.WhenAny(protocol, Task.Delay(Deadline + TimeSpan.FromSeconds(1), CancellationToken.None)).ConfigureAwait(false) != protocol)
                throw new TimeoutException();
            result = await protocol.ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
        }
        catch
        {
            // Never surface exception text, paths, stderr, peer messages or account details. Cancellation, timeout and every
            // malformed or unsupported reply are unavailable, never evidence of logout.
            result = Empty(ProviderStatus.Unavailable);
        }
        finally
        {
            lifetime.Cancel();
            if (child is not null && !child.Stop()) { result = Empty(ProviderStatus.Unavailable); clean = false; }
            cancellation.Dispose();
            if (errors is not null)
            {
                var drained = await Task.WhenAny(errors, Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None)).ConfigureAwait(false);
                if (drained != errors) { result = Empty(ProviderStatus.Unavailable); clean = false; }
                else if (!await errors.ConfigureAwait(false)) { result = Empty(ProviderStatus.Unavailable); clean = false; }
            }
        }
        if (ct.IsCancellationRequested) result = Empty(ProviderStatus.Unavailable);
        return new(clean ? result.Usage : Empty(ProviderStatus.Unavailable).Usage, clean ? result.AccountScope : null, clean);
    }

    private static async Task<(ProviderUsage Usage, string? AccountScope)> ReadProtocolAsync(CliChild child, CancellationToken ct)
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

    // Validate the documented envelope before projection: a tolerant projection that skips one broken window must not turn a
    // malformed reply into an apparently successful partial (or empty) snapshot.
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
                    // Ignore bounded notifications. A server request is never executed or acknowledged.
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
                // Not cancelled with the run: after the kill this read must reach end-of-file, which proves no process of the run
                // still holds the pipe. ReadCheckedAsync bounds the wait.
                var size = await error.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false);
                if (size == 0) return true;
                total += size;
                if (total <= MaxErrorBytes) continue;
                lifetime.Cancel();
                return false;
            }
        }
        catch { lifetime.Cancel(); return false; }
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

/// One short-lived `codex app-server` process with its stdio. Stop kills the whole process tree that is still attached to the root
/// and waits for the root to be reaped (at most two seconds).
internal sealed class CliChild
{
    private readonly Process _process;
    private int _stopped;
    private bool _cleaned;

    private CliChild(Process process) => _process = process;
    internal Stream Input => _process.StandardInput.BaseStream;
    internal Stream Output => _process.StandardOutput.BaseStream;
    internal Stream Error => _process.StandardError.BaseStream;

    internal static CliChild Start(string executable, string workingDirectory)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { "app-server", "--listen", "stdio://" }) start.ArgumentList.Add(argument);
        // An npm or nvm `codex` is a `#!/usr/bin/env node` script whose node sits in the same folder; apps started from the
        // Dock or a desktop launcher often lack that folder on PATH. Only the chosen file's own folder is added.
        var folder = Path.GetDirectoryName(executable);
        var path = start.Environment.TryGetValue("PATH", out var existing) && !string.IsNullOrEmpty(existing) ? existing : "/usr/bin:/bin";
        if (!string.IsNullOrEmpty(folder)) start.Environment["PATH"] = folder + Path.PathSeparator + path;
        var process = Process.Start(start) ?? throw new IOException("Could not start usage source.");
        return new CliChild(process);
    }

    /// Cancellation callbacks never wait or throw.
    internal void Abort()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
    }

    internal bool Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return _cleaned;
        try
        {
            Abort();
            _cleaned = _process.WaitForExit(2000);
        }
        catch { _cleaned = false; }
        finally
        {
            try { _process.StandardInput.Dispose(); } catch { }
            _process.Dispose();
        }
        return _cleaned;
    }
}

/// Which executable the user may connect. Absolute, an existing regular file (a link is followed for the check only), executable,
/// named `codex` (`codex.exe` on Windows test hosts). Nothing is searched on PATH.
internal static class CodexPath
{
    internal static bool IsAcceptable(string path)
    {
        try
        {
            if (path.Length is < 2 or > 4096 || path.IndexOf('\0') >= 0 || !Path.IsPathFullyQualified(path)) return false;
            var expected = OperatingSystem.IsWindows() ? "codex.exe" : "codex";
            if (!string.Equals(Path.GetFileName(path), expected, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
            var info = new FileInfo(path);
            if (!info.Exists) return false;
            var target = info.LinkTarget is null ? info : info.ResolveLinkTarget(returnFinalTarget: true) as FileInfo;
            if (target is null || !target.Exists || (target.Attributes & FileAttributes.Directory) != 0) return false;
            if (OperatingSystem.IsWindows()) return true;
            const UnixFileMode anyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (target.UnixFileMode & anyExecute) != 0;
        }
        catch (Exception) { return false; }
    }

    /// Usual install places, offered in the menu for one click. Only listed when the file is there and acceptable.
    internal static IReadOnlyList<string> Candidates(string home)
    {
        var list = new List<string>();
        void Add(string path) { if (!list.Contains(path) && IsAcceptable(path)) list.Add(path); }
        if (OperatingSystem.IsMacOS()) { Add("/opt/homebrew/bin/codex"); Add("/usr/local/bin/codex"); }
        if (OperatingSystem.IsLinux()) { Add("/usr/local/bin/codex"); Add("/usr/bin/codex"); Add("/home/linuxbrew/.linuxbrew/bin/codex"); }
        foreach (var relative in new[] { ".local/bin/codex", ".npm-global/bin/codex", ".bun/bin/codex", ".volta/bin/codex", ".cargo/bin/codex" })
            Add(Path.Combine(home, relative));
        try
        {
            var nvm = Path.Combine(home, ".nvm", "versions", "node");
            if (Directory.Exists(nvm))
                foreach (var version in Directory.GetDirectories(nvm).OrderDescending(StringComparer.Ordinal))
                    Add(Path.Combine(version, "bin", "codex"));
        }
        catch (Exception) { }
        return list;
    }
}
