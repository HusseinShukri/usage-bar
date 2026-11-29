namespace UsageBar.Core;

/// Writes unexpected errors to a small text file so a crash on someone else's PC can be reported. Only the time, the app version, where
/// it happened and the exception (type, message, stack) are written: never settings, usage numbers or login data.
public static class CrashLog
{
    public const int MaxBytes = 200_000;      // the file is cut back to its newer half when it passes this
    public const int MaxRepeats = 5;          // the same error from the same place is written this many times per run, then counted silently

    private static readonly Dictionary<string, int> Seen = [];
    private static readonly object Gate = new();

    /// Adds one entry. Returns false when it was not written (a repeat past the limit, or the file cannot be written). Never throws.
    public static bool Write(string path, string where, Exception error, string version, DateTimeOffset now)
    {
        try
        {
            lock (Gate)
            {
                var key = where + "|" + error.GetType().FullName + "|" + error.Message;
                Seen[key] = Seen.GetValueOrDefault(key) + 1;
                if (Seen[key] > MaxRepeats) return false;
                var last = Seen[key] == MaxRepeats ? " (repeats of this error are no longer written in this run)" : "";
                var entry = $"[{now:yyyy-MM-dd HH:mm:ss zzz}] Usage Bar {version}, {where}{last}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}";
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                {
                    var old = File.ReadAllText(path); var cut = old.IndexOf("\n[", old.Length / 2, StringComparison.Ordinal);
                    File.WriteAllText(path, cut < 0 ? "" : old[(cut + 1)..]);
                }
                File.AppendAllText(path, entry);
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }

    /// For tests: forget which errors were already seen.
    public static void Reset() { lock (Gate) Seen.Clear(); }
}
