using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using UsageBar.Core;
using UsageBar.Desktop;
using Xunit;

namespace UsageBar.Desktop.Tests;

/// The Codex reader against a synthetic app server (FakeCodex, built as codex.exe). These run on the Windows build host, where
/// Process.Kill(entireProcessTree) walks the same parent-child tree as on macOS and Linux; Unix itself is not exercised here.
[Collection("codex")]
public sealed class CodexReaderTests : IDisposable
{
    private static readonly string Fake = Path.Combine(
        typeof(CodexReaderTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "FakeCodexDir").Value!,
        OperatingSystem.IsWindows() ? "codex.exe" : "codex");
    private readonly string _dir = Directory.CreateTempSubdirectory("ub-codex-").FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private Task<(ProviderUsage Usage, string? Scope)> Read(string scenario) => ReadUntil(scenario, TestContext.Current.CancellationToken);

    private async Task<(ProviderUsage Usage, string? Scope)> ReadUntil(string scenario, CancellationToken ct)
    {
        File.WriteAllText(Path.Combine(_dir, "scenario.txt"), scenario);
        return await CodexReader.ReadAsync(Fake, _dir, ct);
    }

    private bool Alive(string name)
    {
        var file = Path.Combine(_dir, name + ".pid");
        if (!File.Exists(file)) return false;
        try { using var p = Process.GetProcessById(int.Parse(File.ReadAllText(file))); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    [Fact]
    public void The_fake_is_built() => Assert.True(File.Exists(Fake), Fake);

    [Fact]
    public async Task Reads_a_chatgpt_accounts_limits()
    {
        var (usage, scope) = await Read("ok");
        Assert.Equal(ProviderStatus.Ok, usage.Status);
        Assert.Equal(2, usage.Windows.Count);
        Assert.Equal("synthetic-A", scope);
        Assert.Equal("initialize\ninitialized\naccount/read\naccount/rateLimits/read\n", File.ReadAllText(Path.Combine(_dir, "requests.txt")));
        Assert.False(Alive("peer"));
    }

    [Fact]
    public async Task A_notification_before_the_answer_is_ignored()
    {
        var (usage, _) = await Read("notice");
        Assert.Equal(ProviderStatus.Ok, usage.Status);
    }

    [Fact]
    public async Task Only_an_explicit_null_account_is_signed_out()
    {
        Assert.Equal(ProviderStatus.NotInstalled, (await Read("signedout")).Usage.Status);
        Assert.Equal(ProviderStatus.Unavailable, (await Read("apikey")).Usage.Status);
    }

    [Theory]
    [InlineData("early")]
    [InlineData("malformed")]
    public async Task Broken_servers_are_unavailable(string scenario)
    {
        var (usage, scope) = await Read(scenario);
        Assert.Equal(ProviderStatus.Unavailable, usage.Status);
        Assert.Null(scope);
        Assert.False(Alive("peer"));
    }

    [Fact]
    public async Task A_stalled_server_is_stopped_at_the_deadline()
    {
        var clock = Stopwatch.StartNew();
        var (usage, _) = await Read("stall");
        Assert.Equal(ProviderStatus.Unavailable, usage.Status);
        Assert.InRange(clock.Elapsed.TotalSeconds, 9, 16);
        Assert.False(Alive("peer"));
    }

    [Fact]
    public async Task Cancelling_stops_the_server_at_once()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var clock = Stopwatch.StartNew();
        var (usage, _) = await ReadUntil("stall", cancel.Token);
        Assert.Equal(ProviderStatus.Unavailable, usage.Status);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
        Assert.False(Alive("peer"));
    }

    [Fact]
    public async Task The_servers_children_end_with_it()
    {
        var (usage, _) = await Read("tree");
        Assert.Equal(ProviderStatus.Ok, usage.Status);
        Assert.True(File.Exists(Path.Combine(_dir, "grandchild.pid")));
        Assert.False(Alive("peer"));
        Assert.False(Alive("child"));
        Assert.False(Alive("grandchild"));
    }

    [Fact]
    public async Task A_clean_run_says_so()
    {
        File.WriteAllText(Path.Combine(_dir, "scenario.txt"), "tree");
        var run = await CodexReader.ReadCheckedAsync(Fake, _dir, TestContext.Current.CancellationToken);
        Assert.Equal(ProviderStatus.Ok, run.Usage.Status);
        Assert.True(run.Clean);
    }

    [Fact]
    public async Task Stderr_at_the_budget_can_still_be_drained_cleanly()
    {
        File.WriteAllText(Path.Combine(_dir, "scenario.txt"), "stderr-limit");
        var run = await CodexReader.ReadCheckedAsync(Fake, _dir, TestContext.Current.CancellationToken);
        Assert.Equal(ProviderStatus.Ok, run.Usage.Status);
        Assert.Equal("synthetic-A", run.AccountScope);
        Assert.True(run.Clean);
        Assert.False(Alive("peer"));
    }

    [Fact]
    public async Task Stderr_over_the_budget_makes_the_run_unclean()
    {
        File.WriteAllText(Path.Combine(_dir, "scenario.txt"), "stderr-overflow");
        var clock = Stopwatch.StartNew();
        var run = await CodexReader.ReadCheckedAsync(Fake, _dir, TestContext.Current.CancellationToken);
        Assert.Equal(ProviderStatus.Unavailable, run.Usage.Status);
        Assert.Null(run.AccountScope);
        Assert.Empty(run.Usage.Windows);
        Assert.False(run.Clean);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
        Assert.False(Alive("peer"));
    }

    /// A process that escaped the kill and still holds the server's error pipe makes the run unclean: the reading is unavailable
    /// and the bar turns automatic reads off (BarWindow.Feeds). Cleanup holds a handle to the verified synthetic orphan.
    [Fact]
    public async Task An_escaped_process_makes_the_run_unclean()
    {
        File.WriteAllText(Path.Combine(_dir, "scenario.txt"), "orphan");
        var started = DateTime.UtcNow;
        Process? orphan = null;
        var owned = false;
        try
        {
            var run = await CodexReader.ReadCheckedAsync(Fake, _dir, TestContext.Current.CancellationToken);
            using var identity = JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, "grandchild.identity.json")));
            orphan = Process.GetProcessById(identity.RootElement.GetProperty("Pid").GetInt32());
            _ = orphan.SafeHandle; // Keep the identity stable through cleanup; never reopen a pid that could be reused.
            Assert.Equal(identity.RootElement.GetProperty("StartedUtcTicks").GetInt64(), orphan.StartTime.ToUniversalTime().Ticks);
            Assert.Equal(Path.GetFullPath(Fake), orphan.MainModule!.FileName);
            Assert.True(orphan.StartTime.ToUniversalTime() >= started, "the orphan must belong to this fixture run");
            owned = true;
            Assert.False(orphan.HasExited, "the fixture did not leave an orphan");
            Assert.Equal(ProviderStatus.Unavailable, run.Usage.Status);
            Assert.False(run.Clean);
        }
        finally
        {
            try { if (owned && !orphan!.HasExited) { orphan.Kill(); orphan.WaitForExit(5000); } }
            catch (Exception) { }
            finally { orphan?.Dispose(); }
        }
    }

    [Fact]
    public void A_link_named_codex_to_a_script_is_accepted_by_its_own_name()
    {
        // npm and nvm install bin/codex as a link to lib/node_modules/@openai/codex/bin/codex.js: the name is checked on the path
        // as given, the target must be a regular file (executable on Unix).
        var package = Directory.CreateDirectory(Path.Combine(_dir, "lib", "codex-pkg")).FullName;
        var script = Path.Combine(package, "codex.js");
        File.WriteAllText(script, "#!/usr/bin/env node\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var bin = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        var link = Path.Combine(bin, OperatingSystem.IsWindows() ? "codex.exe" : "codex");
        try { File.CreateSymbolicLink(link, script); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Assert.Skip("symbolic links need Developer Mode on this host"); }
        Assert.True(CodexPath.IsAcceptable(link));
        Assert.False(CodexPath.IsAcceptable(script));                       // the target's own name is not codex
        Directory.Delete(package, true);
        Assert.False(CodexPath.IsAcceptable(link));                         // a dangling link
    }

    [Fact]
    public async Task No_path_waits_and_a_wrong_file_is_unavailable()
    {
        Assert.Equal(ProviderStatus.Waiting, (await CodexReader.ReadAsync(null, _dir, TestContext.Current.CancellationToken)).Usage.Status);
        Assert.Equal(ProviderStatus.Unavailable, (await CodexReader.ReadAsync(Path.Combine(_dir, "codex-not-there"), _dir, TestContext.Current.CancellationToken)).Usage.Status);
        Assert.Equal(ProviderStatus.Unavailable, (await CodexReader.ReadAsync("codex", _dir, TestContext.Current.CancellationToken)).Usage.Status);   // never a PATH search
        Assert.Equal(ProviderStatus.Unavailable, (await CodexReader.ReadAsync(Environment.ProcessPath!, _dir, TestContext.Current.CancellationToken)).Usage.Status);  // wrong name
    }
}

[CollectionDefinition("codex", DisableParallelization = true)]
public sealed class CodexCollection;
