using Xunit;

namespace UsageBar.Core.Tests;

public class LimitDetectionTests
{
    [Theory]
    [InlineData("[]")] [InlineData("null")] [InlineData("42")] [InlineData("{}")] [InlineData("{\"rate_limits\":[]}")]
    public void Unknown_shapes_are_not_quota(string json)
    {
        Assert.Empty(CliFeedTests.Claude(json)); Assert.Empty(CliFeedTests.Codex(json));
    }

    [Theory] [InlineData("-1")] [InlineData("101")] [InlineData("1e999")] [InlineData("null")] [InlineData("\"75\"")]
    public void Invalid_percentages_are_not_clamped_into_real_readings(string value)
    {
        Assert.Empty(CliFeedTests.Claude($$"""{"rate_limits":{"five_hour":{"used_percentage":{{value}} } } }"""));
        Assert.Empty(CliFeedTests.Codex($$"""{"rateLimits":{"primary":{"usedPercent":{{value}} } } }"""));
    }

    [Fact] public void Gateway_spend_over_the_limit_is_zero_left_not_unknown()
    {
        var windows = CliFeedTests.Claude("""{"rate_limits":{"spend_limit":{"used_percentage":125.5},"five_hour":{"used_percentage":125.5}}}""");
        var spend = Assert.Single(windows);
        Assert.Equal("spend", spend.Id); Assert.Equal(0, spend.Remaining); Assert.Equal(100, spend.UsedPercent);
    }

    [Fact] public void Only_the_reported_Claude_spend_percentage_is_kept()
    {
        var spend = Assert.Single(CliFeedTests.Claude("""{"rate_limits":{"seven_day":null,"spend_limit":{"used_percentage":24.8,"balance":"unrelated"}}}"""));
        Assert.Equal(("spend", "Extra", 24.8), (spend.Id, spend.Label, spend.Used)); Assert.Null(spend.Detail);
    }

    [Fact] public void Only_the_named_Codex_bucket_is_used_in_a_populated_map()
    {
        Assert.Empty(CliFeedTests.Codex("""{"rateLimits":{"primary":{"usedPercent":90}},"rateLimitsByLimitId":{"other":{"secondary":{"usedPercent":5}}}}"""));
        var w = CliFeedTests.Codex("""{"rateLimits":{"primary":{"usedPercent":5},"secondary":{"usedPercent":40,"resetsAt":"soon"}},"rateLimitsByLimitId":null}""");
        Assert.Equal(["limit", "limit#2"], w.Select(v => v.Id)); Assert.All(w,v => Assert.Null(v.ResetsAt));
    }

    [Fact] public void Window_labels_match_the_reported_duration()
    {
        var w = CliFeedTests.Codex("""{"rateLimits":{"primary":{"usedPercent":5,"windowDurationMins":43200},"secondary":{"usedPercent":8,"windowDurationMins":90}}}""");
        Assert.Equal(["30d", "90m"], w.Select(v => v.Label));
    }
}
