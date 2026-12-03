using System.Diagnostics;
using System.Text;
using System.Text.Json;
using UsageBar.Core;

namespace UsageBar.Desktop;

/// `UsageBar --claude-statusline`: the opt-in Claude Code status-line helper. Reads the status-line JSON from stdin, keeps only
/// the numeric limits and reset times, and replaces claude-usage.json in one rename. It starts no window, no provider process,
/// writes nothing to stdout, and never logs or keeps its input. Same limits and whitelist as the Windows helper.
internal static class StatusLineCapture
{
    private const int MaxInputBytes = 64 * 1024;
    private const int ReadDeadlineMs = 900;
    private const int TotalDeadlineMs = 2500;
    internal const string TempName = "claude-usage.tmp", LockName = "claude-usage.lock";

    internal static int Run(string directory) => Run(directory, Console.OpenStandardInput);

    internal static int Run(string directory, Func<Stream> openInput)
    {
        var captured = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();
        using var cancelled = new CancellationTokenSource();
        try
        {
            // A stuck stdin read must not keep the process alive: only this worker owns it, and on timeout Main returns.
            var input = Task.Run(() => ReadInput(openInput));
            if (!input.Wait(ReadDeadlineMs) || input.Result is not { } bytes) return 1;
            var write = Task.Run(() => Publish(directory, bytes, captured, clock, cancelled.Token));
            var remaining = Math.Max(0, TotalDeadlineMs - (int)clock.ElapsedMilliseconds);
            if (write.Wait(remaining)) return write.Result;
            cancelled.Cancel();
            return 1;
        }
        catch (Exception)
        {
            cancelled.Cancel();
            return 1;
        }
    }

    private static byte[]? ReadInput(Func<Stream> openInput)
    {
        try
        {
            using var input = openInput();
            var bytes = new byte[MaxInputBytes + 1];
            var count = 0;
            while (count < bytes.Length)
            {
                var read = input.Read(bytes, count, bytes.Length - count);
                if (read == 0) return bytes[..count];
                count += read;
            }
            return null;
        }
        catch (Exception) { return null; }
    }

    internal static int Publish(string directory, byte[] bytes, DateTimeOffset captured, Stopwatch clock, CancellationToken cancelled)
    {
        try
        {
            // Validate even ignored strings: JsonDocument can leave their UTF-8 undecoded.
            _ = new UTF8Encoding(false, true).GetCharCount(bytes);
            var offset = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
            using var document = JsonDocument.Parse(bytes.AsMemory(offset), new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return 1;
            var report = Sanitize(document.RootElement, captured);
            cancelled.ThrowIfCancellationRequested();
            AppPaths.EnsureDirectory(directory);
            using var guard = AcquireGuard(directory, clock, cancelled);
            if (guard is null) return 1;
            var latest = ClaudeFeed.Read(directory, DateTimeOffset.UtcNow).FetchedAt;
            cancelled.ThrowIfCancellationRequested();
            // Populated and empty reports both take part in the order guard; the lock covers the comparison AND the rename.
            if (latest is { } previous && previous >= captured) return 0;
            var temporary = Path.Combine(directory, TempName);
            var moved = false;
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var output = new FileStream(temporary, options))
                {
                    output.Write(report);
                    output.Flush(flushToDisk: true);
                }
                cancelled.ThrowIfCancellationRequested();
                if (clock.ElapsedMilliseconds >= TotalDeadlineMs) return 1;
                // rename(2) on macOS and Linux: readers see the old file or the new one, never a half-written one.
                File.Move(temporary, Path.Combine(directory, ClaudeFeed.ReportFileName), overwrite: true);
                moved = true;
                return 0;
            }
            finally
            {
                if (!moved)
                    try { File.Delete(temporary); } catch (Exception) { /* No raw data, no diagnostics. */ }
            }
        }
        catch (Exception) { return 1; }
    }

    /// One writer at a time. FileShare.None is an exclusive flock() on macOS and Linux and a sharing lock on Windows; both are
    /// released by the OS if the process dies.
    private static FileStream? AcquireGuard(string directory, Stopwatch clock, CancellationToken cancelled)
    {
        var path = Path.Combine(directory, LockName);
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        while (clock.ElapsedMilliseconds < TotalDeadlineMs - 250)
        {
            cancelled.ThrowIfCancellationRequested();
            try { return new FileStream(path, options); }
            catch (IOException error) when (error is not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException))
            {
                Thread.Sleep(15);
            }
        }
        return null;
    }

    internal static byte[] Sanitize(JsonElement root, DateTimeOffset captured)
    {
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            writer.WriteString("captured_at", captured);
            writer.WriteStartObject("rate_limits");
            if (root.TryGetProperty("rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Object)
                foreach (var name in new[] { "five_hour", "seven_day", "spend_limit" })
                {
                    if (!limits.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object ||
                        !window.TryGetProperty("used_percentage", out var value) || value.ValueKind != JsonValueKind.Number ||
                        !value.TryGetDouble(out var used) || !double.IsFinite(used) || used < 0 || (used > 100 && name != "spend_limit")) continue;
                    writer.WriteStartObject(name);
                    // Gateways may report spend beyond the cap; the gauge saturates. Plan windows are accepted only in range.
                    writer.WriteNumber("used_percentage", Math.Min(used, 100));
                    if (window.TryGetProperty("resets_at", out var reset) && reset.ValueKind == JsonValueKind.Number &&
                        reset.TryGetInt64(out var seconds) && seconds is > 0 and <= 253402300799L)
                        writer.WriteNumber("resets_at", seconds);
                    writer.WriteEndObject();
                }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return output.ToArray();
    }
}
