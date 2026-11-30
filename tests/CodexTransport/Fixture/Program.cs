using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

// Synthetic protocol peer only. It never reads a real Codex installation or account.
internal static class Program
{
    private static readonly string Root = Environment.CurrentDirectory;
    private static string Scenario => File.ReadAllText(Path.Combine(Root, "scenario.txt"));
    private const string Account = """{"account":{"type":"chatgpt","email":"synthetic@example.invalid","planType":"plus","accountId":"must-not-use-account-read"},"requiresOpenaiAuth":true}""";
    private const string Limits = """{"accountId":"synthetic-A","rateLimits":{"primary":{"usedPercent":25,"windowDurationMins":300,"resetsAt":1893456000},"secondary":{"usedPercent":60,"windowDurationMins":10080}}}""";

    internal static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.SequenceEqual(new[] { "--grandchild" }))
            {
                Pid("grandchild");
                await Task.Delay(60000);
                return 0;
            }
            if (args.SequenceEqual(new[] { "--sleeper" }))
            {
                Pid("child");
                using var grandchild = Spawn("--grandchild");
                await Task.Delay(60000);
                return 0;
            }
            if (!args.SequenceEqual(new[] { "app-server", "--listen", "stdio://" })) return 20;
            Pid("peer");
            if (IsProcessInJob(Process.GetCurrentProcess().Handle, 0, out var inJob) == 0 || inJob == 0) return 31;
            if (GetConsoleWindow() != 0) return 32;
            File.WriteAllText(Path.Combine(Root, "headless-contained.ok"), "1");
            using var child = Spawn("--sleeper");
            await Until(() => File.Exists(Path.Combine(Root, "grandchild.pid")));
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            var scenario = Scenario;
            if (scenario == "early") return 0;
            if (scenario == "malformed-early") { await output.WriteLineAsync("{invalid}"); return 0; }
            if (scenario == "stalled-init") { Stage("init"); await Task.Delay(60000); return 0; }
            if (scenario == "stalled-partial") { await output.WriteAsync("{\"id\":1,\"res"); Stage("partial"); await Task.Delay(60000); return 0; }
            if (scenario == "stderr-flood")
            {
                await Console.OpenStandardError().WriteAsync(new byte[128 * 1024]);
            }
            if (scenario == "oversized")
                await output.WriteLineAsync("{\"method\":\"notice\",\"params\":\"" + new string('x', 65536) + "\"}");
            if (scenario == "flood-lines")
                for (var i = 0; i < 70; i++) await output.WriteLineAsync("{\"method\":\"notice\"}");
            if (scenario == "flood-bytes")
                for (var i = 0; i < 8; i++) await output.WriteLineAsync("{\"method\":\"notice\",\"params\":\"" + new string('x', 40000) + "\"}");
            if (scenario == "deep")
                await output.WriteLineAsync("{\"method\":\"notice\",\"params\":" + new string('[', 40) + "0" + new string(']', 40) + "}");
            if (scenario == "invalid-utf8")
                await output.BaseStream.WriteAsync(new byte[] { 123, 34, 109, 101, 116, 104, 111, 100, 34, 58, 34, 255, 34, 125, 10 });
            using (var init = await Read(input, 1, "initialize"))
            {
                var p = init.RootElement.GetProperty("params");
                Require(p.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(new[] { "capabilities", "clientInfo" }));
                Require(p.GetProperty("clientInfo").GetProperty("name").GetString() == "usagebar");
                Require(p.GetProperty("clientInfo").GetProperty("version").GetString() == "0.2.2");
                Require(p.GetProperty("capabilities").GetProperty("experimentalApi").ValueKind == JsonValueKind.False);
            }
            if (scenario == "server-request")
            {
                await output.WriteLineAsync("""{"id":77,"method":"item/commandExecution/requestApproval","params":{"command":"SYNTHETIC_NEVER_EXECUTE"}}""");
                await NoMore(input);
                return 0;
            }
            if (scenario == "wrong-id") { await output.WriteLineAsync("{\"id\":99,\"result\":{}}"); await NoMore(input); return 0; }
            if (scenario == "rpc-init") { await Error(output, 1); await NoMore(input); return 0; }
            if (scenario == "notification") await output.WriteLineAsync("{\"method\":\"notice\",\"params\":{\"ignore\":\"SYNTHETIC_PRIVATE\"}}");
            await Reply(output, 1, "{\"userAgent\":\"synthetic-fixture\"}");
            using (var initialized = JsonDocument.Parse(await input.ReadLineAsync() ?? throw new InvalidDataException()))
            {
                Require(initialized.RootElement.EnumerateObject().Count() == 1 && initialized.RootElement.GetProperty("method").GetString() == "initialized");
                Record("initialized");
            }
            using (var account = await Read(input, 2, "account/read"))
            {
                var p = account.RootElement.GetProperty("params");
                Require(p.EnumerateObject().Count() == 1 && p.GetProperty("refreshToken").ValueKind == JsonValueKind.False);
            }
            if (scenario == "stalled-account") { Stage("account"); await Task.Delay(60000); return 0; }
            if (scenario == "rpc-account") { await Error(output, 2); await NoMore(input); return 0; }
            var accountResult = scenario switch
            {
                "signed-out" => """{"account":null,"requiresOpenaiAuth":true}""",
                "null-auth-false" => """{"account":null,"requiresOpenaiAuth":false}""",
                "missing-account" => """{"requiresOpenaiAuth":true}""",
                "missing-auth" => """{"account":null}""",
                "wrong-auth" => """{"account":null,"requiresOpenaiAuth":"true"}""",
                "wrong-account" => """{"account":true,"requiresOpenaiAuth":true}""",
                "alternate" => """{"account":{"type":"apiKey"},"requiresOpenaiAuth":true}""",
                "wrong-type" => """{"account":{"type":"CHATGPT"},"requiresOpenaiAuth":true}""",
                "duplicate" => """{"account":{"type":"chatgpt"},"account":null,"requiresOpenaiAuth":true}""",
                _ => Account,
            };
            await Reply(output, 2, accountResult);
            if (accountResult != Account) { await NoMore(input); return 0; }
            using (var limits = await Read(input, 3, "account/rateLimits/read"))
                Require(limits.RootElement.GetProperty("params").EnumerateObject().Count() == 0);
            if (scenario == "stalled-limits") { Stage("limits"); await Task.Delay(60000); return 0; }
            if (scenario == "rpc-limits") { await Error(output, 3); await NoMore(input); return 0; }
            var quota = scenario switch
            {
                "empty" => """{"accountId":"synthetic-A","rateLimits":{"primary":null,"secondary":null}}""",
                "no-scope" or "scope-from-account" => Limits.Replace("\"accountId\":\"synthetic-A\",", ""),
                "scope-B" => """{"accountId":"synthetic-B","rateLimits":{"primary":{"usedPercent":0,"windowDurationMins":300}}}""",
                "long-scope" => Limits.Replace("synthetic-A", new string('a', 257)),
                "control-scope" => Limits.Replace("synthetic-A", "bad\\nidentity"),
                "wrong-scope" => Limits.Replace("\"synthetic-A\"", "42"),
                "bad-limit" => Limits.Replace("\"usedPercent\":25", "\"usedPercent\":101"),
                "bad-duration" => Limits.Replace("\"windowDurationMins\":300", "\"windowDurationMins\":-1"),
                "bad-reset" => Limits.Replace("\"resetsAt\":1893456000", "\"resetsAt\":\"bad\""),
                "missing-limits" => "{}",
                "wrong-limits" => """{"rateLimits":null}""",
                "map-null-only" => """{"rateLimitsByLimitId":null}""",
                "invalid-limit-id" => Limits.Replace("\"rateLimits\":{", "\"rateLimits\":{\"limitId\":42,"),
                "map-codex" => """{"accountId":"synthetic-map","rateLimits":{"primary":{"usedPercent":99}},"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":25,"windowDurationMins":300},"secondary":{"usedPercent":60,"windowDurationMins":10080}}}}""",
                "map-other" => """{"rateLimits":{"primary":{"usedPercent":99}},"rateLimitsByLimitId":{"other":{"primary":{"usedPercent":99}}}}""",
                "empty-bad-scope" => """{"accountId":42,"rateLimits":{"primary":null,"secondary":null}}""",
                "malformed-result" => "[]",
                _ => Limits,
            };
            File.WriteAllText(Path.Combine(Root, "protocol.ok"), "1");
            await Reply(output, 3, quota);
            if (scenario == "success-exit") return 0;
            await NoMore(input);
            return 0;
        }
        catch
        {
            // Fixed test-only marker, never any protocol data or exception text.
            File.WriteAllText(Path.Combine(Root, "fixture.failed"), "1");
            return 90;
        }
    }
    private static void Pid(string name) => File.WriteAllText(Path.Combine(Root, name + ".pid"), Environment.ProcessId.ToString());
    private static void Stage(string stage) => File.WriteAllText(Path.Combine(Root, "stage"), stage);
    private static void Record(string method) => File.AppendAllText(Path.Combine(Root, "trace.txt"), method + "\n");
    private static void Require(bool value) { if (!value) throw new InvalidDataException(); }
    private static async Task Until(Func<bool> predicate)
    {
        var timer = Stopwatch.StartNew();
        while (!predicate() && timer.ElapsedMilliseconds < 3000) await Task.Delay(10);
        Require(predicate());
    }
    private static Process Spawn(string argument) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, argument)
    {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root,
    }) ?? throw new InvalidDataException();
    private static async Task<JsonDocument> Read(StreamReader input, int id, string method)
    {
        var doc = JsonDocument.Parse(await input.ReadLineAsync() ?? throw new InvalidDataException());
        var root = doc.RootElement;
        Require(root.EnumerateObject().Count() == 3 && root.GetProperty("id").GetInt32() == id && root.GetProperty("method").GetString() == method);
        Record(method);
        return doc;
    }
    private static Task Reply(StreamWriter output, int id, string result) => output.WriteLineAsync("{\"id\":" + id + ",\"result\":" + result + "}");
    private static Task Error(StreamWriter output, int id) => output.WriteLineAsync("{\"id\":" + id + ",\"error\":{\"code\":-1,\"message\":\"SYNTHETIC_PRIVATE_NEVER_DISPLAY\"}}");
    private static async Task NoMore(StreamReader input)
    {
        if (await input.ReadLineAsync() is not null) File.WriteAllText(Path.Combine(Root, "unexpected-rpc"), "1");
        await Task.Delay(60000);
    }
    [DllImport("kernel32.dll")] private static extern int IsProcessInJob(nint process, nint job, out int result);
    [DllImport("kernel32.dll")] private static extern nint GetConsoleWindow();
}
