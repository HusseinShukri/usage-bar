using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Text.Json;
using UsageBar.Core;

namespace UsageBar;

/// Opt-in stdin adapter only: no console, provider process, settings or raw-data logging.
internal static partial class ClaudeCapture
{
    private const int MaxInputBytes = 64 * 1024;
    private const int ReadDeadlineMs = 900;
    private const int TotalDeadlineMs = 2500;

    internal static int Run(string directory)
    {
        var captured = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();
        using var cancelled = new CancellationTokenSource();
        try
        {
            // Redirected WinExe stdin may be a synchronous Win32 handle. Cancelling ReadAsync,
            // or disposing that handle on the caller, need not interrupt ReadFile. Only this
            // background worker owns it. On timeout Main returns; a stuck read cannot keep the
            // process alive, and the read worker is never allowed to publish anything.
            var input = Task.Run(ReadInput);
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

    private static byte[]? ReadInput()
    {
        try
        {
            using var input = Console.OpenStandardInput();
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

    private static int Publish(string directory, byte[] bytes, DateTimeOffset captured, Stopwatch clock, CancellationToken cancelled)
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
            Directory.CreateDirectory(directory);
            using var guard = AcquireGuard(directory, clock, cancelled);
            if (guard is null) return 1;
            var latest = ClaudeFeed.Read(directory, DateTimeOffset.UtcNow).FetchedAt;
            cancelled.ThrowIfCancellationRequested();
            // Both populated and empty successful envelopes participate in the order guard.
            // The lock covers comparison AND same-directory atomic replacement.
            if (latest is { } previous && previous >= captured) return 0;
            var temporary = Path.Combine(directory, "claude-usage.tmp");
            var moved = false;
            try
            {
                using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    output.Write(report);
                    output.Flush(flushToDisk: true);
                }
                cancelled.ThrowIfCancellationRequested();
                if (clock.ElapsedMilliseconds >= TotalDeadlineMs) return 1;
                AtomicPublish(temporary, Path.Combine(directory, ClaudeFeed.ReportFileName));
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

    private static FileStream? AcquireGuard(string directory, Stopwatch clock, CancellationToken cancelled)
    {
        var path = Path.Combine(directory, "claude-usage.lock");
        while (clock.ElapsedMilliseconds < TotalDeadlineMs - 250)
        {
            cancelled.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                Thread.Sleep(15);
            }
        }
        return null;
    }


    private static void AtomicPublish(string temporary, string target)
    {
        // FILE_RENAME_INFO_EX, REPLACE_IF_EXISTS | POSIX_SEMANTICS. Unlike
        // MoveFileEx/ReplaceFile, concurrent delete-sharing readers keep their
        // old handle while the directory name switches in one operation.
        var name = Encoding.Unicode.GetBytes(Path.GetFullPath(target) + "\0");
        var lengthOffset = 2 * IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(uint);
        var info = new byte[nameOffset + name.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(info, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(lengthOffset), (uint)name.Length - 2);
        name.CopyTo(info, nameOffset);
        using var file = CreateFile(temporary, 0x00010000, 7, 0, 3, 0, 0); // DELETE, all sharing, OPEN_EXISTING
        if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        unsafe
        {
            fixed (byte* pointer = info)
                if (!SetFileInformationByHandle(file, 22, pointer, (uint)info.Length))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint sharing, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, void* information, uint bytes);

    private static byte[] Sanitize(JsonElement root, DateTimeOffset captured)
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
                    // Gateways may report spend beyond the cap; the gauge saturates, while
                    // plan quota windows are still accepted only in their documented range.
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
