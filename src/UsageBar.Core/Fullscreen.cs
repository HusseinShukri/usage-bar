namespace UsageBar.Core;

public readonly record struct Box(int Left, int Top, int Right, int Bottom);

public static class Fullscreen
{
    private static readonly HashSet<string> ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    /// A window counts as fullscreen when it covers the whole monitor (taskbar included) and is not the desktop or the taskbar.
    /// A maximized window stops at the taskbar, so it does not count.
    public static bool Covers(Box window, Box monitor, string className) =>
        !ShellClasses.Contains(className)
        && window.Left <= monitor.Left && window.Top <= monitor.Top && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;
}
