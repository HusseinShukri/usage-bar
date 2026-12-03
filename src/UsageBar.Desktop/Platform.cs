using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UsageBar.Desktop;

/// Values only this build has (the shared BarSettings file keeps its Windows schema).
internal sealed class DesktopSettings
{
    /// The codex executable the user connected, or null.
    public string? CodexPath { get; set; }

    /// Read Codex on every refresh tick and at start. Off by default: Codex is then read only when the user asks (Refresh now,
    /// double-click, connecting it, switching it on). Turned off by the bar after any run whose clean-up it could not confirm.
    public bool CodexAuto { get; set; }

    internal static DesktopSettings Load(string path)
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(path), DesktopJson.Default.DesktopSettings) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    internal void Save(string path)
    {
        try
        {
            AppPaths.EnsureDirectory(Path.GetDirectoryName(path)!);
            UsageBar.Core.AtomicFile.WriteText(path, JsonSerializer.Serialize(this, DesktopJson.Default.DesktopSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DesktopSettings))]
internal sealed partial class DesktopJson : JsonSerializerContext;

/// One bar per user: an exclusive lock on bar.lock (flock on macOS and Linux), held for the life of the process. The OS drops it
/// when the process ends, however it ends.
internal static class SingleInstance
{
    internal static FileStream? TryAcquire(string directory)
    {
        AppPaths.EnsureDirectory(directory);
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try { return new FileStream(Path.Combine(directory, "bar.lock"), options); }
        catch (IOException e) when (IsLockContention(e.HResult)) { return null; }
    }

    // FileStream reports ERROR_SHARING_VIOLATION as a Windows HRESULT; on Unix it reports the raw EWOULDBLOCK errno.
    private static bool IsLockContention(int code) =>
        OperatingSystem.IsWindows() ? code == unchecked((int)0x80070020) :
        OperatingSystem.IsMacOS() ? code == 35 : OperatingSystem.IsLinux() && code == 11;
}

/// "Start at login": a LaunchAgent on macOS, an XDG autostart entry on Linux. Written only when the user switches it on,
/// removed when switched off. Not offered on Windows (the Windows app has its own).
internal static class Autostart
{
    internal const string Label = "io.github.husseinshukri.usagebar";

    internal static bool Supported => OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    internal static string EntryPath(string home, string? xdgConfig) => OperatingSystem.IsMacOS()
        ? Path.Combine(home, "Library", "LaunchAgents", Label + ".plist")
        : Path.Combine(!string.IsNullOrEmpty(xdgConfig) && Path.IsPathRooted(xdgConfig) ? xdgConfig : Path.Combine(home, ".config"), "autostart", "usagebar.desktop");

    private static string Entry => EntryPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));

    private static string? Expected => Supported && StablePath.Executable is { Length: > 0 } exe &&
        exe.AsSpan().IndexOfAny((char)10, (char)13, (char)0) < 0 ? OperatingSystem.IsMacOS() ? LaunchAgent(exe) : DesktopEntry(exe) : null;

    internal static bool IsOn()
    {
        try { return Expected is { } text && Matches(new FileInfo(Entry), Encoding.UTF8.GetBytes(text)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Matches(FileInfo file, byte[] bytes) => file.Exists && file.LinkTarget is null &&
        (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 && file.Length == bytes.Length &&
        File.ReadAllBytes(file.FullName).AsSpan().SequenceEqual(bytes);

    internal static bool Set(bool on) => Expected is { } contents && SetEntry(Entry, contents, on);

    internal static bool SetEntry(string entry, string contents, bool on)
    {
        try
        {
            var file = new FileInfo(entry); var bytes = Encoding.UTF8.GetBytes(contents);
            if (Matches(file, bytes)) { if (!on) file.Delete(); return true; }
            if (file.Exists || file.LinkTarget is not null || Directory.Exists(entry)) return false;
            if (!on) return true;
            Directory.CreateDirectory(file.DirectoryName!);
            UsageBar.Core.AtomicFile.WriteText(entry, contents, overwrite: false);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string LaunchAgent(string exe) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
        "<plist version=\"1.0\">\n<dict>\n" +
        $"  <key>Label</key>\n  <string>{Label}</string>\n" +
        $"  <key>ProgramArguments</key>\n  <array>\n    <string>{SecurityElement.Escape(exe)}</string>\n  </array>\n" +
        "  <key>RunAtLoad</key>\n  <true/>\n" +
        "  <key>ProcessType</key>\n  <string>Interactive</string>\n" +
        "  <key>LimitLoadToSessionType</key>\n  <string>Aqua</string>\n" +
        "</dict>\n</plist>\n";

    internal static string DesktopEntry(string exe) =>
        "[Desktop Entry]\nType=Application\nName=Usage Bar\nComment=Claude and Codex usage on the screen edge\n" +
        $"Exec={ExecQuote(exe)}\nIcon=usagebar\nTerminal=false\nX-GNOME-Autostart-enabled=true\n";

    /// Quotes one Exec argument as the Desktop Entry spec asks. Inside double quotes " ` $ and \ take a backslash, and the file's
    /// own string escaping is applied first, so that backslash is written twice (a literal \ becomes four); % is written %%.
    internal static string ExecQuote(string argument)
    {
        var quoted = new StringBuilder("\"");
        foreach (var c in argument)
        {
            if (c == '%') quoted.Append("%%");
            else if (c == '\\') quoted.Append(@"\\\\");
            else if (c is '"' or '`' or '$') quoted.Append(@"\\").Append(c);
            else quoted.Append(c);
        }
        return quoted.Append('"').ToString();
    }
}

/// A second start of the bar cannot open a window of its own (one bar per user), so it leaves this file for the running bar, which
/// shows itself and opens when it sees it. This is the way back to a hidden or misplaced bar on a desktop without a tray.
internal static class ShowRequest
{
    internal const string FileName = "show.request";

    internal static bool Post(string directory)
    {
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var _ = new FileStream(Path.Combine(directory, FileName), options);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool Take(string directory)
    {
        var path = Path.Combine(directory, FileName);
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// The statusLine field for ~/.claude/settings.json. It names this program and the data folder the bar reads, both absolute and
/// quoted for sh, so the helper writes where the bar looks even when Claude Code runs with a different environment (USAGEBAR_DIR or
/// XDG_CONFIG_HOME set only in a shell profile). The bar never edits Claude's settings itself.
internal static class ClaudeSetup
{
    internal static string StatusLine(string exe, string dataDir)
    {
        static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
        var command = Quote(exe) + " --claude-statusline --dir " + Quote(dataDir) + "; printf 'Claude Code'";
        return "\"statusLine\": {\n  \"type\": \"command\",\n  \"command\": " + System.Text.Json.JsonSerializer.Serialize(command) + "\n}";
    }
}

/// The program path to write into files that outlive this process: the login entry and the Claude status-line setup.
/// macOS runs a quarantined copy that Finder has not moved from a random read-only "App Translocation" folder, which is gone after
/// a restart: an entry naming it would point nowhere. There the installed copy is named instead (~/Applications, then
/// /Applications), and nothing when there is none.
internal static class StablePath
{
    internal static string? Executable => OperatingSystem.IsMacOS()
        ? Resolve(Environment.ProcessPath, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), File.Exists)
        : Environment.ProcessPath;

    internal static string? Resolve(string? processPath, string home, Func<string, bool> exists)
    {
        // <random>/AppTranslocation/<id>/d/UsageBar.app/Contents/MacOS/UsageBar
        var at = processPath?.IndexOf("/AppTranslocation/", StringComparison.Ordinal) ?? -1;
        var inside = at < 0 ? -1 : processPath!.IndexOf("/d/", at, StringComparison.Ordinal);
        if (inside < 0) return processPath;
        foreach (var applications in new[] { home + "/Applications/", "/Applications/" })
            if (applications + processPath![(inside + 3)..] is var installed && exists(installed)) return installed;
        return null;
    }
}
