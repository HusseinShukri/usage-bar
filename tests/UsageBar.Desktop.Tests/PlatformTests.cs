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
    public void Saving_desktop_settings_does_not_modify_the_previous_file()
    {
        var dir = Directory.CreateTempSubdirectory("ub-settings-");
        try
        {
            var path = Path.Combine(dir.FullName, "desktop.json");
            new DesktopSettings { CodexPath = "/old/codex" }.Save(path);
            var original = File.ReadAllText(path);
            using var before = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            new DesktopSettings { CodexPath = "/new/codex", CodexAuto = true }.Save(path);
            Assert.Equal("/new/codex", DesktopSettings.Load(path).CodexPath);
            using var reader = new StreamReader(before);
            Assert.Equal(original, reader.ReadToEnd());
            Assert.Single(Directory.GetFiles(dir.FullName));
        }
        finally { dir.Delete(true); }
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

    // What macOS reports for a quarantined copy that Finder has not moved: a random read-only folder that is gone after a restart.
    private const string Translocated = "/private/var/folders/x4/x00kny5x0_5dsnmmxhtw6hc80000gn/T/AppTranslocation/8130B3C3-BA58-491D-8D63-38239988150B/d/UsageBar.app/Contents/MacOS/UsageBar";

    [Fact]
    public void A_copy_macOS_runs_from_a_temporary_folder_is_recorded_as_the_installed_app()
    {
        const string installed = "/Users/u/Applications/UsageBar.app/Contents/MacOS/UsageBar";
        Assert.Equal(installed, StablePath.Resolve(Translocated, "/Users/u", path => path == installed));
    }

    [Fact]
    public void A_temporary_copy_with_no_app_in_the_home_folder_is_recorded_as_the_one_in_Applications()
    {
        const string installed = "/Applications/UsageBar.app/Contents/MacOS/UsageBar";
        Assert.Equal(installed, StablePath.Resolve(Translocated, "/Users/u", path => path == installed));
    }

    [Fact]
    public void A_temporary_copy_that_is_installed_nowhere_has_no_path_worth_recording() =>
        Assert.Null(StablePath.Resolve(Translocated, "/Users/u", _ => false));

    [Fact]
    public void The_copy_in_the_home_folder_is_preferred_to_the_one_in_Applications() =>
        Assert.Equal("/Users/u/Applications/UsageBar.app/Contents/MacOS/UsageBar", StablePath.Resolve(Translocated, "/Users/u", _ => true));

    [Theory]
    [InlineData("/Users/u/Applications/UsageBar.app/Contents/MacOS/UsageBar")]
    [InlineData("/home/u/.local/opt/usagebar/UsageBar")]
    [InlineData("/home/u/d/AppTranslocation notes/UsageBar")]
    [InlineData(null)]
    public void A_program_that_runs_where_it_is_installed_is_recorded_as_it_is(string? path) =>
        Assert.Equal(path, StablePath.Resolve(path, "/Users/u", _ => throw new InvalidOperationException("nothing to look up")));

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
