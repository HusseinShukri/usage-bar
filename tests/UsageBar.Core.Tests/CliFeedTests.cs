using System.Text.Json;
using Xunit;

namespace UsageBar.Core.Tests;

public class CliFeedTests
{
    internal static IReadOnlyList<UsageWindow> Claude(string body) { using var doc = JsonDocument.Parse(body); return UsageParsers.ParseClaude(doc.RootElement); }
    internal static IReadOnlyList<UsageWindow> Codex(string body) { using var doc = JsonDocument.Parse(body); return UsageParsers.ParseCodex(doc.RootElement); }
    [Fact]
    public void Codex_uses_its_meter_bucket_not_a_different_limit_or_account_balance()
    {
        var result = """{"rateLimits":{"primary":{"usedPercent":99}},"rateLimitsByLimitId":{"other":{"primary":{"usedPercent":98}},"codex":{"primary":{"usedPercent":30,"windowDurationMins":300,"resetsAt":1893456000},"secondary":{"usedPercent":60,"windowDurationMins":10080}}}}""";
        var limits = Codex(result);
        Assert.Equal(["session", "weekly"], limits.Select(w => w.Id));
        Assert.Equal([70d, 40d], limits.Select(w => w.Remaining));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), limits[0].ResetsAt);
    }

    [Fact] public void Neither_adapter_accepts_an_unrelated_source_as_a_CLI_quota()
    {
        Assert.Empty(Claude("""{"five_hour":{"utilization":100},"limits":[{"kind":"session","percent":30}]}"""));
        Assert.Empty(Codex("""{"rate_limit":{"primary_window":{"used_percent":100}}}"""));
        Assert.Empty(Codex("""{"rateLimits":{"limitId":"other","primary":{"usedPercent":50}}}"""));
    }

    [Fact]
    public void Claude_reads_only_status_line_quota_windows()
    {
        var input = """{"context_window":{"used_percentage":99},"rate_limits":{"five_hour":{"used_percentage":0,"resets_at":1893456000},"seven_day":{"used_percentage":100},"other":{"used_percentage":76}}}""";
        var limits = Claude(input);
        Assert.Equal(["session", "weekly"], limits.Select(w => w.Id));
        Assert.Equal([100d, 0d], limits.Select(w => w.Remaining));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), limits[0].ResetsAt);
        Assert.Null(limits[1].ResetsAt);
    }
}
