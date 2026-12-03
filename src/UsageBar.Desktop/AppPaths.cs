namespace UsageBar.Desktop;

/// Where settings and the Claude report live. USAGEBAR_DIR redirects everything (test copies never touch the real files).
internal static class AppPaths
{
    internal static readonly string Dir = Resolve(Environment.GetEnvironmentVariable("USAGEBAR_DIR"),
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static string SettingsPath => Path.Combine(Dir, "settings.json");
    internal static string DesktopPath => Path.Combine(Dir, "desktop.json");
    internal static string CrashLogPath => Path.Combine(Dir, "crash.log");

    internal static string Resolve(string? custom, string? xdgConfig, string home)
    {
        if (!string.IsNullOrEmpty(custom)) return custom;
        if (OperatingSystem.IsMacOS()) return Path.Combine(home, "Library", "Application Support", "UsageBar");
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageBar-desktop");
        // XDG: only an absolute XDG_CONFIG_HOME counts; anything else means the default.
        var config = !string.IsNullOrEmpty(xdgConfig) && Path.IsPathRooted(xdgConfig) ? xdgConfig : Path.Combine(home, ".config");
        return Path.Combine(config, "UsageBar");
    }

    /// Creates the directory readable by this user only (0700 on macOS and Linux).
    internal static void EnsureDirectory(string directory)
    {
        if (OperatingSystem.IsWindows()) { Directory.CreateDirectory(directory); return; }
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
