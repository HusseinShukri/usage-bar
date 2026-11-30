internal static class CaptureHarness
{
    private static int Main(string[] args)
    {
        var directory = Environment.GetEnvironmentVariable("USAGEBAR_DIR");
        if (args is not ["--claude-statusline"] || string.IsNullOrEmpty(directory)) return 2;
        return UsageBar.ClaudeCapture.Run(directory);
    }
}
