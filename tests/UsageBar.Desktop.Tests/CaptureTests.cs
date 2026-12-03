using System.Diagnostics;
using System.Text;
using System.Text.Json;
using UsageBar.Core;
using UsageBar.Desktop;
using Xunit;

namespace UsageBar.Desktop.Tests;

public sealed class CaptureTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ub-capture-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private const string Envelope = """
        {"session_id":"secret-session","cwd":"/home/someone/project","model":{"id":"m"},"transcript_path":"/tmp/t.jsonl",
         "rate_limits":{"five_hour":{"used_percentage":12.5,"resets_at":1893456000},"seven_day":{"used_percentage":40},
                        "spend_limit":{"used_percentage":140},"other":{"used_percentage":5}}}
        """;

    private static Stream Input(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Keeps_only_the_numeric_limits()
    {
        Assert.Equal(0, StatusLineCapture.Run(_dir, () => Input(Envelope)));
        var text = File.ReadAllText(Path.Combine(_dir, ClaudeFeed.ReportFileName));
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("someone", text);
        Assert.DoesNotContain("other", text);
        using var doc = JsonDocument.Parse(text);
        var limits = doc.RootElement.GetProperty("rate_limits");
        Assert.Equal(12.5, limits.GetProperty("five_hour").GetProperty("used_percentage").GetDouble());
        Assert.Equal(1893456000, limits.GetProperty("five_hour").GetProperty("resets_at").GetInt64());
        Assert.Equal(100, limits.GetProperty("spend_limit").GetProperty("used_percentage").GetDouble());   // spend over the cap saturates
        var usage = ClaudeFeed.Read(_dir, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(ProviderStatus.Ok, usage.Status);
        Assert.Equal(3, usage.Windows.Count);
        Assert.False(File.Exists(Path.Combine(_dir, StatusLineCapture.TempName)));
    }

    [Fact]
    public void A_report_without_limits_is_waiting_not_zero()
    {
        Assert.Equal(0, StatusLineCapture.Run(_dir, () => Input("""{"model":{"id":"m"}}""")));
        var usage = ClaudeFeed.Read(_dir, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(ProviderStatus.Waiting, usage.Status);
        Assert.Empty(usage.Windows);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("")]
    public void Rejects_malformed_input_without_writing(string text)
    {
        Assert.Equal(1, StatusLineCapture.Run(_dir, () => Input(text)));
        Assert.False(File.Exists(Path.Combine(_dir, ClaudeFeed.ReportFileName)));
    }

    [Fact]
    public void Rejects_oversized_and_invalid_utf8_input()
    {
        Assert.Equal(1, StatusLineCapture.Run(_dir, () => Input("{\"x\":\"" + new string('a', 70_000) + "\"}")));
        Assert.Equal(1, StatusLineCapture.Run(_dir, () => new MemoryStream([0x7b, 0x22, 0x61, 0x22, 0x3a, 0x22, 0xff, 0x22, 0x7d])));
        Assert.False(File.Exists(Path.Combine(_dir, ClaudeFeed.ReportFileName)));
    }

    [Fact]
    public void An_older_capture_never_replaces_a_newer_one()
    {
        var bytes = Encoding.UTF8.GetBytes(Envelope);
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        Assert.Equal(0, StatusLineCapture.Publish(_dir, bytes, now, Stopwatch.StartNew(), CancellationToken.None));
        Assert.Equal(0, StatusLineCapture.Publish(_dir, Encoding.UTF8.GetBytes("""{"rate_limits":{}}"""), now.AddSeconds(-1), Stopwatch.StartNew(), CancellationToken.None));
        var usage = ClaudeFeed.Read(_dir, DateTimeOffset.UtcNow);
        Assert.Equal(now.ToUnixTimeMilliseconds(), usage.FetchedAt!.Value.ToUnixTimeMilliseconds());
        Assert.Equal(ProviderStatus.Ok, usage.Status);
    }

    [Fact]
    public void Concurrent_writers_leave_the_newest_report_and_no_temporary_file()
    {
        var start = DateTimeOffset.UtcNow.AddSeconds(-30);
        var bytes = Encoding.UTF8.GetBytes(Envelope);
        Parallel.For(0, 12, i => StatusLineCapture.Publish(_dir, bytes, start.AddSeconds(i), Stopwatch.StartNew(), CancellationToken.None));
        var usage = ClaudeFeed.Read(_dir, DateTimeOffset.UtcNow);
        Assert.Equal(start.AddSeconds(11).ToUnixTimeMilliseconds(), usage.FetchedAt!.Value.ToUnixTimeMilliseconds());
        Assert.False(File.Exists(Path.Combine(_dir, StatusLineCapture.TempName)));
    }

    [Fact]
    public void A_held_lock_makes_the_helper_give_up_within_its_deadline()
    {
        Directory.CreateDirectory(_dir);
        using var held = new FileStream(Path.Combine(_dir, StatusLineCapture.LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var clock = Stopwatch.StartNew();
        Assert.Equal(1, StatusLineCapture.Publish(_dir, Encoding.UTF8.GetBytes(Envelope), DateTimeOffset.UtcNow, Stopwatch.StartNew(), CancellationToken.None));
        Assert.InRange(clock.ElapsedMilliseconds, 0, 3000);
        Assert.False(File.Exists(Path.Combine(_dir, ClaudeFeed.ReportFileName)));
    }
}
