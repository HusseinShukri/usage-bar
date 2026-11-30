using System.Diagnostics;
using UsageBar.Core;

internal static class Program
{
    private static string Root = "";
    private static string Peer => Path.Combine(Root, "peer", "codex.exe");
    private static readonly string[] AllMethods = ["initialize", "initialized", "account/read", "account/rateLimits/read"];

    internal static async Task<int> Main(string[] args)
    {
        Root = args[0];
        Directory.CreateDirectory(Root);
        var selected = args.Length > 1 ? args[1] : "all";
        if (selected == "--host") { await Read(Peer, args[2], CancellationToken.None); return 0; }
        if (selected == "real-empty")
        {
            var read = await Read(args[2], args[3], CancellationToken.None);
            Check(read.Usage.Status == ProviderStatus.NotInstalled && read.Usage.Windows.Count == 0 && read.AccountScope is null,
                "Owned empty file-only Codex home must return explicit signed out.");
            Console.WriteLine("PASS real-empty (no real account records read)");
            return 0;
        }
        var failures = new List<string>();
        var passed = new List<string>();
        async Task Test(string name, Func<Task> body)
        {
            if (selected != "all" && selected != name) return;
            try { await body(); passed.Add(name); Console.WriteLine("PASS " + name); }
            catch (Exception e) { failures.Add(name + ": " + e.GetType().Name + " " + e.Message); Console.WriteLine("FAIL " + failures[^1]); }
            finally { CleanupFailedFixtureProcesses(); }
        }
#if LAUNCH_FAULT_TEST
        await Test("injected-launch-failure", async () =>
        {
            var cwd = ScenarioRoot("quotas");
            File.WriteAllText(Path.Combine(cwd, "inject-launch-failure"), "1");
            Empty(await Read(Peer, cwd, CancellationToken.None), ProviderStatus.Unavailable);
            AssertGone(cwd, 3);
        });
#endif
        await Test("no-opt-in", async () =>
        {
            foreach (var path in new string?[] { null, "", "  " })
            {
                var read = await Read(path, Root, CancellationToken.None);
                Empty(read, ProviderStatus.Waiting);
            }
        });
        await Test("quotas", async () =>
        {
            var (read, cwd) = await Observe("quotas");
            Check(read.Usage.Status == ProviderStatus.Ok, "Supported synthetic quota result must be Ok.");
            Check(read.Usage.Windows.Select(w => w.UsedPercent).SequenceEqual(new[] { 25d, 60d }), "Return the complete fresh snapshot.");
            Check(read.AccountScope == "synthetic-A", "Use only rate-limit accountId.");
            Check(read.Usage.Windows[0].ResetsAt == DateTimeOffset.FromUnixTimeSeconds(1893456000), "Preserve quota reset.");
            Methods(cwd, AllMethods);
        });
        await Test("signed-out", async () =>
        {
            var (read, cwd) = await Observe("signed-out");
            Empty(read, ProviderStatus.NotInstalled);
            Methods(cwd, AllMethods[..3]);
        });
        await Test("empty", async () => Empty((await Observe("empty")).Read, ProviderStatus.Waiting));
        await Test("map-codex", async () =>
        {
            var read = (await Observe("map-codex")).Read;
            Check(read.Usage.Status == ProviderStatus.Ok && read.AccountScope == "synthetic-map" && read.Usage.Windows.Select(w => w.UsedPercent).SequenceEqual(new[] { 25d, 60d }), "Project the Codex bucket, never an unrelated fallback bucket.");
        });
        await Test("map-other", async () => Empty((await Observe("map-other")).Read, ProviderStatus.Waiting));
        foreach (var scenario in new[] { "null-auth-false", "missing-account", "missing-auth", "wrong-auth", "wrong-account", "alternate", "wrong-type", "duplicate" })
            await Test(scenario, async () =>
            {
                var (read, cwd) = await Observe(scenario);
                Empty(read, ProviderStatus.Unavailable);
                Methods(cwd, AllMethods[..3]);
            });
        foreach (var scenario in new[] { "no-scope", "scope-from-account" })
            await Test(scenario, async () =>
            {
                var (read, _) = await Observe(scenario);
                Check(read.Usage.Status == ProviderStatus.Ok && read.Usage.Windows.Count == 2 && read.AccountScope is null, "A missing scope must not use account/read identity or email.");
            });
        await Test("fresh-snapshots", async () =>
        {
            var a = (await Observe("quotas")).Read;
            Empty((await Observe("empty")).Read, ProviderStatus.Waiting);
            var b = (await Observe("scope-B")).Read;
            Check(a.AccountScope == "synthetic-A" && b.AccountScope == "synthetic-B", "Scope must come from each independent result.");
            Check(b.Usage.Windows.Count == 1 && b.Usage.Windows[0].UsedPercent == 0 && b.Usage.FetchedAt >= a.Usage.FetchedAt, "No merged old window; genuine zero survives.");
        });
        foreach (var scenario in new[] { "long-scope", "control-scope", "wrong-scope", "empty-bad-scope", "bad-limit", "bad-duration", "bad-reset", "missing-limits", "wrong-limits", "map-null-only", "invalid-limit-id", "malformed-result", "wrong-id", "rpc-init", "rpc-account", "rpc-limits", "server-request" })
            await Test(scenario, async () => Empty((await Observe(scenario)).Read, ProviderStatus.Unavailable));
        await Test("notification", async () =>
        {
            var read = (await Observe("notification")).Read;
            Check(read.Usage.Status == ProviderStatus.Ok && read.Usage.Windows.Count == 2, "Bounded notifications may be ignored without execution.");
        });
        foreach (var scenario in new[] { "oversized", "flood-lines", "flood-bytes", "deep", "invalid-utf8", "stderr-flood", "malformed-early", "early" })
            await Test(scenario, async () => Empty((await Observe(scenario)).Read, ProviderStatus.Unavailable));
        await Test("early-exit-races", async () =>
        {
            for (var i = 0; i < 8; i++) Empty((await Observe("early")).Read, ProviderStatus.Unavailable);
        });
        await Test("success-exit-races", async () =>
        {
            for (var i = 0; i < 8; i++)
            {
                var read = (await Observe("success-exit")).Read;
                Check(read.Usage.Status == ProviderStatus.Ok, "A fully received result survives an early root exit, but not its descendants.");
            }
        });
        foreach (var scenario in new[] { "stalled-init", "stalled-partial", "stalled-account", "stalled-limits" })
            await Test("cancel-" + scenario, async () =>
            {
                var cwd = ScenarioRoot(scenario);
                using var cancellation = new CancellationTokenSource();
                var task = Read(Peer, cwd, cancellation.Token);
                await Until(() => File.Exists(Path.Combine(cwd, "stage")), 4000);
                var timer = Stopwatch.StartNew();
                cancellation.Cancel();
                var read = await task.WaitAsync(TimeSpan.FromSeconds(3));
                Empty(read, ProviderStatus.Unavailable);
                Check(timer.ElapsedMilliseconds < 3000, "Cancellation must stop a held-open read promptly.");
                AssertGone(cwd, 3);
            });
        await Test("pre-cancel", async () =>
        {
            var cwd = ScenarioRoot("quotas");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Empty(await Read(Peer, cwd, cancellation.Token), ProviderStatus.Unavailable);
            Check(!File.Exists(Path.Combine(cwd, "peer.pid")), "Do not launch after cancellation.");
        });
        foreach (var scenario in new[] { "stalled-partial", "stalled-limits" })
            await Test("timeout-" + scenario, async () =>
            {
                var timer = Stopwatch.StartNew();
                Empty((await Observe(scenario)).Read, ProviderStatus.Unavailable);
                Check(timer.ElapsedMilliseconds is >= 8500 and < 12500, "The total ten-second budget must include every stalled stage.");
            });
        foreach (var point in new[] { "stage", "peer.pid" })
            await Test("host-closure-" + point, async () =>
            {
                var cwd = ScenarioRoot("stalled-partial");
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root };
                start.ArgumentList.Add(Root); start.ArgumentList.Add("--host"); start.ArgumentList.Add(cwd);
                using var host = Process.Start(start) ?? throw new InvalidOperationException("Could not create owned host.");
                try
                {
                    await Until(() => File.Exists(Path.Combine(cwd, point)), 5000);
                    host.Kill(entireProcessTree: false); // Prove job closure, not Process.Kill(tree).
                    await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                    await Until(() => AllGone(cwd), 3000);
                    AssertGone(cwd, point == "stage" ? 3 : 1);
                }
                finally { if (!host.HasExited) host.Kill(entireProcessTree: false); }
            });
        await Test("invalid-paths", async () =>
        {
            var missing = Path.Combine(Root, "absent", "codex.exe");
            var invalid = Path.Combine(Root, "not-an-exe", "codex.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(invalid)!);
            File.WriteAllText(invalid, "not an executable");
            foreach (var exe in new[] { "codex.exe", ".\\codex.exe", "C:codex.exe", "\\\\invalid\\share\\codex.exe", "\\\\?\\C:\\codex.exe", "\"" + Peer + "\"", Peer + ":stream", Peer.Replace("codex.exe", "codex.cmd"), missing, invalid, Root })
                Empty(await Read(exe, Root, CancellationToken.None), ProviderStatus.Unavailable);
            foreach (var cwd in new[] { ".", "relative", "\\\\invalid\\share", missing, Peer })
                Empty(await Read(Peer, cwd, CancellationToken.None), ProviderStatus.Unavailable);
        });
        await Test("no-unowned-kill", async () =>
        {
            // A same-name fixture outside the usage job must survive usage cleanup.
            var cwd = ScenarioRoot("quotas");
            var start = new ProcessStartInfo(Peer, "--grandchild") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cwd };
            using var unrelated = Process.Start(start) ?? throw new InvalidOperationException("Could not create owned sentinel.");
            try
            {
                await Until(() => File.Exists(Path.Combine(cwd, "grandchild.pid")), 3000);
                Check((await Observe("quotas")).Read.Usage.Status == ProviderStatus.Ok, "Usage must succeed independently.");
                Check(!unrelated.HasExited, "Never kill by executable name or unrelated PID.");
            }
            finally { if (!unrelated.HasExited) unrelated.Kill(entireProcessTree: false); await unrelated.WaitForExitAsync(); }
        });
        if (passed.Count + failures.Count == 0) { Console.WriteLine("No selected test."); return 2; }
        File.WriteAllLines(Path.Combine(Root, "results.txt"), passed.Select(x => "PASS " + x).Concat(failures.Select(x => "FAIL " + x)));
        Console.WriteLine($"RESULT {passed.Count} passed; {failures.Count} failed");
        return failures.Count == 0 ? 0 : 1;
    }

    private static string ScenarioRoot(string scenario)
    {
        var cwd = Path.Combine(Root, "case-" + scenario + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cwd);
        File.WriteAllText(Path.Combine(cwd, "scenario.txt"), scenario);
        return cwd;
    }
    private static async Task<((ProviderUsage Usage, string? AccountScope) Read, string Cwd)> Observe(string scenario)
    {
        var cwd = ScenarioRoot(scenario);
        var start = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
        var read = await Read(Peer, cwd, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(13));
        Check(timer.ElapsedMilliseconds < 12500, "Read and reap must have a bounded wall-clock budget.");
        if (scenario is "early" or "malformed-early") Check(timer.ElapsedMilliseconds < 3000, "Early root exit must not wait for inherited descendant pipes or the protocol timeout.");
        Check(File.Exists(Path.Combine(cwd, "headless-contained.ok")), "Peer must run headless inside a job from its entrypoint.");
        Check(!File.Exists(Path.Combine(cwd, "unexpected-rpc")), "No RPC beyond the four allowed messages.");
        AssertGone(cwd, 3);
        Check(read.Usage.Id == "codex" && read.Usage.Name == "Codex" && read.Usage.Message == "", "No peer data in names or error messages.");
        if (read.Usage.Status == ProviderStatus.Ok)
            Check(read.Usage.FetchedAt >= start && read.Usage.FetchedAt <= DateTimeOffset.UtcNow, "Timestamp the fresh successful observation.");
        else Check(read.Usage.FetchedAt is null, "No observation timestamp for non-data results.");
        return (read, cwd);
    }
    private static void Methods(string cwd, string[] expected)
    {
        Check(File.ReadAllLines(Path.Combine(cwd, "trace.txt")).SequenceEqual(expected), "Only the exact read-only protocol in order.");
        Check(!File.Exists(Path.Combine(cwd, "fixture.failed")), "The peer must validate exact arguments and request parameters.");
    }
    private static void Empty((ProviderUsage Usage, string? AccountScope) read, ProviderStatus status)
    {
        Check(read.Usage.Status == status, "Expected " + status + ", got " + read.Usage.Status + ".");
        Check(read.Usage.Windows.Count == 0 && read.AccountScope is null && read.Usage.FetchedAt is null && read.Usage.Message == "", "Non-data results cannot retain figures, scope, peer errors or timestamps.");
    }
    private static string[] PidFiles(string cwd) => Directory.GetFiles(cwd, "*.pid");
    private static bool Gone(string file)
    {
        if (!int.TryParse(File.ReadAllText(file), out var pid)) return false;
        try { using var process = Process.GetProcessById(pid); return process.HasExited; }
        catch (ArgumentException) { return true; }
    }
    private static bool AllGone(string cwd) => PidFiles(cwd).All(Gone);
    private static void AssertGone(string cwd, int minimum)
    {
        var files = PidFiles(cwd);
        Check(files.Length >= minimum, "Synthetic descendants must actually have been started.");
        Check(files.All(Gone), "Owned root, child and grandchild must be gone before the result returns.");
    }
    private static async Task Until(Func<bool> predicate, int milliseconds)
    {
        var timer = Stopwatch.StartNew();
        while (!predicate() && timer.ElapsedMilliseconds < milliseconds) await Task.Delay(10);
        Check(predicate(), "Owned process fixture did not reach the required state before deadline.");
    }
    private static void CleanupFailedFixtureProcesses()
    {
        // This is a test-failure safety net only. Each candidate was started by this
        // fixture; pin the handle and verify its exact executable before killing.
        foreach (var file in Directory.EnumerateFiles(Root, "*.pid", SearchOption.AllDirectories))
        {
            if (!int.TryParse(File.ReadAllText(file), out var pid)) continue;
            try
            {
                using var process = Process.GetProcessById(pid);
                _ = process.Handle;
                if (!process.HasExited && string.Equals(process.MainModule?.FileName, Peer, StringComparison.OrdinalIgnoreCase))
                { process.Kill(entireProcessTree: false); process.WaitForExit(2000); }
            }
            catch (ArgumentException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static Task<(ProviderUsage Usage, string? AccountScope)> Read(string? exe, string cwd, CancellationToken ct)
        => UsageBar.CodexUsage.ReadAsync(exe, cwd, ct);
}
