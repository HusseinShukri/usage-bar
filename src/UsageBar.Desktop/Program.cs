using Avalonia;

namespace UsageBar.Desktop;

internal static class Program
{
    internal static readonly string Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0";

    /// Writes an unexpected error to crash.log next to the settings (see CrashLog). Never throws.
    internal static void Log(string where, Exception error) => UsageBar.Core.CrashLog.Write(AppPaths.CrashLogPath, where, error, Version, DateTimeOffset.Now);

    [STAThread]
    private static int Main(string[] args)
    {
        // The status-line helper runs beside the bar: it neither takes the single-instance lock nor starts any UI.
        if (args.Contains("--claude-statusline")) return CaptureDirectory(args, AppPaths.Dir) is { } dir ? StatusLineCapture.Run(dir) : 2;
        if (args is ["--version"]) { Console.WriteLine("Usage Bar " + Version); return 0; }
        if (args is ["--snapshot", .. var rest]) return Snapshot.Run(rest);
        if (args is ["--fullscreen-probe", .. var diagnostics]) return FullscreenProbe.RunDiagnostics(diagnostics, Console.Out, Console.Error);
        if (args.Any(a => a is not ("--window" or "--demo"))) { Console.Error.WriteLine("Usage: UsageBar [--window] [--demo]"); return 2; }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) Log("unhandled, the app closed", x); };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("background task", e.Exception); e.SetObserved(); };
        FileStream? instance;
        try { instance = SingleInstance.TryAcquire(AppPaths.Dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine("Usage Bar cannot open its settings folder or lock file. Check that the folder is writable.");
            return 1;
        }
        if (instance is null)
        {
            if (ShowRequest.Post(AppPaths.Dir)) return 0;
            Console.Error.WriteLine("Usage Bar could not notify the running bar. Check that its settings folder is writable.");
            return 1;
        }
        using (instance)
        {
            BarApp.Demo = args.Contains("--demo");
            BarApp.PlainWindow = args.Contains("--window");
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }
    }

    /// `--claude-statusline [--dir <absolute folder>]`: the folder the copied setup names wins over the environment of the shell
    /// Claude Code was started from. Anything else is refused (null).
    internal static string? CaptureDirectory(string[] args, string fallback) => args switch
    {
        ["--claude-statusline"] => fallback,
        ["--claude-statusline", "--dir", var dir] when dir.Length < 4096 && dir.IndexOf('\0') < 0 && Path.IsPathFullyQualified(dir) => dir,
        _ => null,
    };

    internal static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<BarApp>()
        .UsePlatformDetect()
        .With(new MacOSPlatformOptions { ShowInDock = false });
}
