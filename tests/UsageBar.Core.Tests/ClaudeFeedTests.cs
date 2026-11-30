using Xunit;

namespace UsageBar.Core.Tests;

public sealed class ClaudeFeedTests
{
    private static readonly DateTimeOffset Captured = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Fact]
    public void Reading_keeps_the_actual_capture_time_and_raw_quota_on_every_reread()
    {
        using var fixture = new FeedDirectory();
        fixture.Report("""{"captured_at":"2026-01-02T03:04:05+00:00","rate_limits":{"five_hour":{"used_percentage":64,"resets_at":1767323100}}}""");
        var first = ClaudeFeed.Read(fixture.Path, Captured.AddMinutes(1));
        var later = ClaudeFeed.Read(fixture.Path, Captured.AddDays(2));
        Assert.Equal(ProviderStatus.Ok, first.Status);
        Assert.Equal("claude", first.Id);
        Assert.Equal("Claude", first.Name);
        Assert.Equal(Captured, first.FetchedAt);
        Assert.Equal(Captured, later.FetchedAt);
        Assert.Equal(ProviderStatus.Ok, later.Status);
        var quota = Assert.Single(later.Windows);
        Assert.Equal("session", quota.Id);
        Assert.Equal(64, quota.UsedPercent);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1767323100), quota.ResetsAt);
    }

    [Fact]
    public void Missing_and_successful_empty_reports_replace_numbers_without_claiming_sign_out()
    {
        using var fixture = new FeedDirectory();
        var missing = ClaudeFeed.Read(fixture.Path, Captured);
        Assert.Equal("Waiting", missing.Status.ToString());
        Assert.Empty(missing.Windows);
        Assert.Null(missing.FetchedAt);
        fixture.Report("""{"captured_at":"2026-01-02T03:04:05+00:00","rate_limits":{"seven_day":{"used_percentage":82}}}""");
        Assert.Single(ClaudeFeed.Read(fixture.Path, Captured).Windows);
        fixture.Report("""{"captured_at":"2026-01-02T03:04:05+00:00","rate_limits":{}}""");
        var empty = ClaudeFeed.Read(fixture.Path, Captured.AddMinutes(1));
        Assert.Equal("Waiting", empty.Status.ToString());
        Assert.Empty(empty.Windows);
        Assert.Equal(Captured, empty.FetchedAt);
        File.Delete(System.IO.Path.Combine(fixture.Path, ClaudeFeed.ReportFileName));
        File.WriteAllText(System.IO.Path.Combine(fixture.Path, "cache.json"), "synthetic-unrelated-file");
        Assert.Equal("Waiting", ClaudeFeed.Read(fixture.Path, Captured).Status.ToString());
    }

    [Fact]
    public void A_different_complete_report_drops_every_previous_window()
    {
        using var fixture = new FeedDirectory();
        fixture.Report("""{"captured_at":"2026-01-02T03:04:05Z","rate_limits":{"five_hour":{"used_percentage":12},"seven_day":{"used_percentage":23}}}""");
        Assert.Equal(2, ClaudeFeed.Read(fixture.Path, Captured).Windows.Count);
        fixture.Report("""{"captured_at":"2026-01-02T03:04:05Z","rate_limits":{"spend_limit":{"used_percentage":100}}}""");
        var replacement = ClaudeFeed.Read(fixture.Path, Captured);
        var only = Assert.Single(replacement.Windows);
        Assert.Equal("spend", only.Id);
        Assert.Equal("Extra", only.Label);
        Assert.Equal(0, only.Remaining);
        Assert.Null(only.Detail);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{\"captured_at\":")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"captured_at\":\"not-a-time\",\"rate_limits\":{}}")]
    [InlineData("{\"captured_at\":\"2026-01-02T03:04:06Z\",\"rate_limits\":{}}")]
    [InlineData("{\"captured_at\":\"2026-01-02T03:04:05Z\",\"rate_limits\":[]}")]
    [InlineData("{\"captured_at\":\"2026-01-02T03:04:05Z\",\"rate_limits\":{},\"session_id\":\"synthetic-private\"}")]
    [InlineData("{\"captured_at\":\"2026-01-02T03:04:05Z\",\"rate_limits\":{\"other\":{\"used_percentage\":5}}}")]
    [InlineData("{\"captured_at\":\"2026-01-02T03:04:05Z\",\"rate_limits\":{\"five_hour\":{\"used_percentage\":2,\"account\":\"synthetic-private\"}}}")]
    public void An_invalid_or_non_sanitized_report_is_unavailable_without_numbers(string json)
    {
        using var fixture = new FeedDirectory();
        fixture.Report(json);
        var result = ClaudeFeed.Read(fixture.Path, Captured);
        Assert.Equal("Unavailable", result.Status.ToString());
        Assert.Empty(result.Windows);
        Assert.Null(result.FetchedAt);
        Assert.DoesNotContain("synthetic-private", result.Message);
    }

    [Fact]
    public void Oversized_and_unreadable_owned_reports_are_unavailable()
    {
        using var fixture = new FeedDirectory();
        fixture.Report("{\"captured_at\":\"2026-01-02T03:04:05Z\",\"rate_limits\":{}}" + new string(' ', 4097));
        Assert.Equal("Unavailable", ClaudeFeed.Read(fixture.Path, Captured).Status.ToString());
        fixture.Report("{}");
        using var held = new FileStream(System.IO.Path.Combine(fixture.Path, ClaudeFeed.ReportFileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal("Unavailable", ClaudeFeed.Read(fixture.Path, Captured).Status.ToString());
    }

    private sealed class FeedDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "claude-fixtures", Guid.NewGuid().ToString("N"));
        public FeedDirectory() => Directory.CreateDirectory(Path);
        public void Report(string json) => File.WriteAllText(System.IO.Path.Combine(Path, ClaudeFeed.ReportFileName), json);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    [Fact]
    public void Feed_exposes_the_owned_directory_reader()
    {
        var adapter = typeof(ProviderUsage).Assembly.GetType("UsageBar.Core.ClaudeFeed");
        Assert.NotNull(adapter);
        var read = adapter.GetMethod("Read", [typeof(string), typeof(DateTimeOffset)]);
        Assert.NotNull(read);
        Assert.Equal(typeof(ProviderUsage), read.ReturnType);
    }
}
