using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Controls.ApplicationLifetimes;
using UsageBar.Desktop;
using Xunit;

namespace UsageBar.Desktop.Tests;

public sealed class PlatformTests
{
    [Fact]
    public void A_test_directory_overrides_everything() =>
        Assert.Equal("/tmp/ub-test", AppPaths.Resolve("/tmp/ub-test", "/x", "/home/u"));

    [Theory]
    [InlineData("/usr/bin/UsageBar", "\"/usr/bin/UsageBar\"")]
    [InlineData("/opt/my app/UsageBar", "\"/opt/my app/UsageBar\"")]
    [InlineData("/opt/a$b/x", "\"/opt/a\\\\$b/x\"")]
    [InlineData("/opt/100%/x", "\"/opt/100%%/x\"")]
    [InlineData("/opt/a\\b", "\"/opt/a\\\\\\\\b\"")]
    public void Exec_lines_are_quoted_as_the_desktop_entry_spec_asks(string path, string expected) =>
        Assert.Equal(expected, Autostart.ExecQuote(path));

    [Fact]
    public void The_launch_agent_is_a_valid_property_list_with_the_escaped_path()
    {
        var text = Autostart.LaunchAgent("/Applications/A&B <x>.app/Contents/MacOS/UsageBar");
        var doc = XDocument.Parse(text, LoadOptions.None);
        var strings = doc.Descendants("string").Select(s => s.Value).ToList();
        Assert.Contains("io.github.husseinshukri.usagebar", strings);
        Assert.Contains("/Applications/A&B <x>.app/Contents/MacOS/UsageBar", strings);
        Assert.NotNull(doc.Descendants("true").SingleOrDefault());
    }

    [Fact]
    public void The_desktop_entry_names_the_running_program()
    {
        var text = Autostart.DesktopEntry("/home/u/.local/opt/usagebar/UsageBar");
        Assert.StartsWith("[Desktop Entry]\n", text);
        Assert.Contains("\nExec=\"/home/u/.local/opt/usagebar/UsageBar\"\n", text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_login_toggle_preserves_an_unrelated_or_modified_entry(bool enable)
    {
        var dir = Directory.CreateTempSubdirectory("ub-entry-");
        try
        {
            var path = Path.Combine(dir.FullName, "login-entry");
            const string ours = "owned login entry\n", other = "other login entry\n";
            File.WriteAllText(path, other);
            Assert.False(Autostart.SetEntry(path, ours, enable));
            Assert.Equal(other, File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_login_toggle_creates_an_entry_once_and_removes_its_own_bytes()
    {
        var dir = Directory.CreateTempSubdirectory("ub-entry-");
        try
        {
            var path = Path.Combine(dir.FullName, "login-entry");
            const string ours = "owned login entry\n";
            Assert.True(Autostart.SetEntry(path, ours, true));
            Assert.Equal(ours, File.ReadAllText(path));
            Assert.True(Autostart.SetEntry(path, ours, true));
            Assert.True(Autostart.SetEntry(path, ours, false));
            Assert.False(File.Exists(path));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Only_an_absolute_file_named_codex_is_accepted()
    {
        Assert.False(CodexPath.IsAcceptable("codex"));
        Assert.False(CodexPath.IsAcceptable(""));
        Assert.False(CodexPath.IsAcceptable(Path.Combine(Path.GetTempPath(), "no-such-dir", OperatingSystem.IsWindows() ? "codex.exe" : "codex")));
        Assert.False(CodexPath.IsAcceptable(Environment.ProcessPath!));
    }

    [Fact]
    public void Desktop_settings_round_trip_and_tolerate_a_broken_file()
    {
        var dir = Directory.CreateTempSubdirectory("ub-settings-").FullName;
        try
        {
            var path = Path.Combine(dir, "desktop.json");
            new DesktopSettings { CodexPath = "/opt/homebrew/bin/codex" }.Save(path);
            Assert.Equal("/opt/homebrew/bin/codex", DesktopSettings.Load(path).CodexPath);
            File.WriteAllText(path, "{broken");
            Assert.Null(DesktopSettings.Load(path).CodexPath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_second_bar_does_not_get_the_lock()
    {
        var dir = Directory.CreateTempSubdirectory("ub-lock-").FullName;
        try
        {
            using var first = SingleInstance.TryAcquire(dir);
            Assert.NotNull(first);
            Assert.Null(SingleInstance.TryAcquire(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_capture_takes_an_explicit_directory_only_when_it_is_absolute()
    {
        var abs = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ub-dir"));
        Assert.Equal("/fallback", Program.CaptureDirectory(["--claude-statusline"], "/fallback"));
        Assert.Equal(abs, Program.CaptureDirectory(["--claude-statusline", "--dir", abs], "/fallback"));
        Assert.Null(Program.CaptureDirectory(["--claude-statusline", "--dir", "relative/dir"], "/fallback"));
        Assert.Null(Program.CaptureDirectory(["--claude-statusline", "--dir"], "/fallback"));
        Assert.Null(Program.CaptureDirectory(["--claude-statusline", "--other", abs], "/fallback"));
        Assert.Null(Program.CaptureDirectory(["--claude-statusline", "--dir", abs, "x"], "/fallback"));
    }

    [Fact]
    public void The_copied_status_line_names_the_program_and_the_data_folder_quoted_for_the_shell()
    {
        var field = ClaudeSetup.StatusLine("/Users/o'neil/Applications/UsageBar.app/Contents/MacOS/UsageBar", "/Users/o'neil/Library/Application Support/UsageBar");
        using var doc = JsonDocument.Parse("{" + field + "}");
        var line = doc.RootElement.GetProperty("statusLine");
        Assert.Equal("command", line.GetProperty("type").GetString());
        Assert.Equal("'/Users/o'\\''neil/Applications/UsageBar.app/Contents/MacOS/UsageBar' --claude-statusline --dir '/Users/o'\\''neil/Library/Application Support/UsageBar'; printf 'Claude Code'",
            line.GetProperty("command").GetString());
    }

    [Fact]
    public void Reopening_the_running_app_requests_the_bar_but_an_ordinary_activation_does_not()
    {
        var dir = Directory.CreateTempSubdirectory("ub-reopen-");
        try
        {
            BarApp.RequestReopen(ActivationKind.Background, dir.FullName);
            Assert.False(ShowRequest.Take(dir.FullName));
            BarApp.RequestReopen(ActivationKind.Reopen, dir.FullName);
            Assert.True(ShowRequest.Take(dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_second_start_leaves_one_show_request_for_the_running_bar()
    {
        var dir = Directory.CreateTempSubdirectory("ub-show-").FullName;
        try
        {
            Assert.False(ShowRequest.Take(dir));
            ShowRequest.Post(dir);
            ShowRequest.Post(dir);
            Assert.True(ShowRequest.Take(dir));
            Assert.False(ShowRequest.Take(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
