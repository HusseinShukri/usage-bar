using System.Diagnostics;
using UsageBar.Desktop;
using Xunit;

namespace UsageBar.Desktop.Tests;

public sealed class StartupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ub-startup-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_unusable_settings_folder_or_lock_file_is_not_a_second_launch(bool blockLockFile)
    {
        var directory = blockLockFile ? _dir : Path.Combine(_dir, "not-a-directory");
        if (blockLockFile) Directory.CreateDirectory(Path.Combine(directory, "bar.lock"));
        else File.WriteAllText(directory, "keep this file");

        var (code, error) = Launch(directory);

        Assert.Equal(1, code);
        Assert.Contains("settings folder", error);
        Assert.DoesNotContain(directory, error);
        Assert.False(File.Exists(Path.Combine(directory, ShowRequest.FileName)));
        if (!blockLockFile) Assert.Equal("keep this file", File.ReadAllText(directory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_second_launch_succeeds_only_if_it_posts_the_show_request(bool blockRequest)
    {
        using var owner = File.Open(Path.Combine(_dir, "bar.lock"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var request = Path.Combine(_dir, ShowRequest.FileName);
        if (blockRequest) Directory.CreateDirectory(request);

        var (code, error) = Launch(_dir);

        Assert.Equal(blockRequest ? 1 : 0, code);
        Assert.Equal(!blockRequest, File.Exists(request));
        if (blockRequest) Assert.Contains("notify", error);
        else Assert.Empty(error);
    }

    [Fact]
    public void An_unlocked_file_from_a_previous_run_does_not_prevent_startup()
    {
        File.WriteAllText(Path.Combine(_dir, "bar.lock"), "");
        using var instance = SingleInstance.TryAcquire(_dir);
        Assert.NotNull(instance);
        Assert.False(File.Exists(Path.Combine(_dir, ShowRequest.FileName)));
    }

    private static (int Code, string Error) Launch(string directory)
    {
        var app = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "UsageBar.exe" : "UsageBar");
        var start = new ProcessStartInfo(app, "--demo") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        start.Environment["USAGEBAR_DIR"] = directory;
        using var process = Process.Start(start)!;
        if (!process.WaitForExit(10_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5_000);
            Assert.Fail("Startup opened a window or hung instead of returning a status.");
        }
        return (process.ExitCode, process.StandardError.ReadToEnd());
    }
}
