using System.Diagnostics;
using System.Text;
using System.Text.Json;

// Synthetic `codex app-server` for the Usage Bar transport tests. The scenario comes from scenario.txt in the working directory
// the reader starts it in; process ids go to *.pid files there so the tests can check every process ended.
var root = Environment.CurrentDirectory;
void Pid(string name)
{
    using var process = Process.GetCurrentProcess();
    // Publish the identity together, before the readiness pid file. Cleanup must match this exact process, not just a pid.
    File.WriteAllText(Path.Combine(root, name + ".identity.json"), JsonSerializer.Serialize(new
    {
        Pid = Environment.ProcessId, StartedUtcTicks = process.StartTime.ToUniversalTime().Ticks,
    }));
    File.WriteAllText(Path.Combine(root, name + ".pid"), Environment.ProcessId.ToString());
}
Process Spawn(string argument) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, argument) { UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true })!;

if (args is ["--grandchild"]) { Pid("grandchild"); Thread.Sleep(60_000); return 0; }
if (args is ["--sleeper"]) { Pid("child"); Spawn("--grandchild"); Thread.Sleep(60_000); return 0; }
// Starts a grandchild and exits at once: the grandchild is orphaned, so no parent-child walk from the peer reaches it.
if (args is ["--orphaner"]) { Pid("child"); Spawn("--grandchild"); return 0; }
if (args is not ["app-server", "--listen", "stdio://"]) return 20;
Pid("peer");
var scenario = File.ReadAllText(Path.Combine(root, "scenario.txt")).Trim();
if (scenario == "tree")
{
    Spawn("--sleeper");
    for (var i = 0; i < 200 && !File.Exists(Path.Combine(root, "grandchild.pid")); i++) Thread.Sleep(25);
}
if (scenario == "orphan")
{
    using (var orphaner = Spawn("--orphaner")) orphaner.WaitForExit();
    for (var i = 0; i < 200 && !File.Exists(Path.Combine(root, "grandchild.pid")); i++) Thread.Sleep(25);
}
if (scenario == "early") return 0;
var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
if (scenario == "malformed") { output.WriteLine("{bad"); Thread.Sleep(60_000); return 0; }
if (scenario == "notice") output.WriteLine("""{"method":"remoteControl/status/changed","params":{}}""");
while (input.ReadLine() is { } line)
{
    using var request = JsonDocument.Parse(line);
    var method = request.RootElement.GetProperty("method").GetString();
    File.AppendAllText(Path.Combine(root, "requests.txt"), method + "\n");
    switch (method)
    {
        case "initialize":
            if (scenario == "stall") { Thread.Sleep(60_000); return 0; }
            if (scenario is "stderr-limit" or "stderr-overflow")
            {
                // Benign fixed output: exactly the reader's 64 KiB budget, or one extra byte. No descendants or external I/O.
                var bytes = new byte[64 * 1024 + (scenario == "stderr-overflow" ? 1 : 0)];
                Array.Fill(bytes, (byte)'e');
                var error = Console.OpenStandardError();
                error.Write(bytes);
                error.Flush();
            }
            output.WriteLine("""{"id":1,"result":{"userAgent":"fake"}}""");
            break;
        case "initialized": break;
        case "account/read":
            if (request.RootElement.GetProperty("params").GetProperty("refreshToken").GetBoolean()) return 21;
            output.WriteLine(scenario switch
            {
                "signedout" => """{"id":2,"result":{"account":null,"requiresOpenaiAuth":true}}""",
                "apikey" => """{"id":2,"result":{"account":{"type":"apiKey"},"requiresOpenaiAuth":true}}""",
                _ => """{"id":2,"result":{"account":{"type":"chatgpt","email":"synthetic@example.invalid","planType":"plus"},"requiresOpenaiAuth":true}}""",
            });
            break;
        case "account/rateLimits/read":
            output.WriteLine("""{"id":3,"result":{"accountId":"synthetic-A","rateLimits":{"primary":{"usedPercent":25,"windowDurationMins":300,"resetsAt":1893456000},"secondary":{"usedPercent":60,"windowDurationMins":10080}}}}""");
            break;
        default: return 22;
    }
}
return 0;
