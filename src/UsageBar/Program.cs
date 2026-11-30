namespace UsageBar;

internal static class Program
{
    internal static readonly string Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0";

    /// Writes an unexpected error to crash.log next to the settings (see CrashLog). Never throws.
    internal static void Log(string where, Exception error) => UsageBar.Core.CrashLog.Write(Path.Combine(BarWindow.Dir, "crash.log"), where, error, Version, DateTimeOffset.Now);

    [STAThread]
    private static void Main(string[] args)
    {
        // Capture can run beside the bar: it neither takes the UI mutex nor logs its input.
        if (args.Contains("--claude-statusline")) { Environment.ExitCode = args is ["--claude-statusline"] ? ClaudeCapture.Run(BarWindow.Dir) : 2; return; }
        // Anything nobody caught is written down before the app closes, so a crash can be reported.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) Log("unhandled, the app closed", x); };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("background task", e.Exception); e.SetObserved(); };
        // --snapshot <prefix> [ok|rate|expired|low] [scale]: draw to PNG files, no window, no mouse, then exit.
        var snap = Array.IndexOf(args, "--snapshot");
        if (snap >= 0 && snap + 1 < args.Length)
        {
            var variant = snap + 2 < args.Length ? args[snap + 2] : "ok";
            var scale = snap + 3 < args.Length && float.TryParse(args[snap + 3], System.Globalization.CultureInfo.InvariantCulture, out var sc) ? sc : 1.25f;
            BarWindow.Snapshot(args[snap + 1], variant, scale);
            return;
        }
        // --record-throw <prefix> <scale>: the drop being pulled off, thrown, bouncing and splashing into another edge, as PNG frames
        if (Array.IndexOf(args, "--record-throw") is var rt and >= 0 && rt + 2 < args.Length && float.TryParse(args[rt + 2], System.Globalization.CultureInfo.InvariantCulture, out var rtScale))
        {
            BarWindow.RecordThrow(args[rt + 1], rtScale);
            return;
        }
        var rec = Array.IndexOf(args, "--record");
        if (rec >= 0 && rec + 3 < args.Length && Enum.TryParse<UsageBar.Core.Side>(args[rec + 2], true, out var recSide)
            && float.TryParse(args[rec + 3], System.Globalization.CultureInfo.InvariantCulture, out var recScale))
        {
            BarWindow.Record(args[rec + 1], recSide, recScale, args.Contains("peek"), args.FirstOrDefault(a => a.StartsWith("data=")) is { } d ? d[5..] : "ok");
            return;
        }
        // One bar only. A second launch just exits. A test copy (USAGEBAR_DIR set) has its own lock.
        var lockName = Environment.GetEnvironmentVariable("USAGEBAR_DIR") is { Length: > 0 } ? @"Local\UsageBar.SingleInstance.Test" : @"Local\UsageBar.SingleInstance";
        using var mutex = new Mutex(true, lockName, out var first);
        if (!first) return;
        new BarWindow(demo: args.Contains("--demo")).Run();
    }
}
