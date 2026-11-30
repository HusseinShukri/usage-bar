using Xunit;

namespace UsageBar.Core.Tests;

public class FeedStateTests
{
    static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch.AddYears(55);
    static ProviderUsage Reading(string id, double used, DateTimeOffset at) =>
        new(id, id == "claude" ? "Claude" : "Codex", [new("5h", used, at.AddHours(5))], ProviderStatus.Ok, at);

    [Fact] public void An_enabled_peer_that_has_not_reported_is_visible_and_not_signed_out()
    {
        var rows = ProviderView.Select([Reading("codex", 100, At)], ProviderView.Normalize(null));
        Assert.Equal(["claude", "codex"], rows.Select(r => r.Id));
        Assert.Equal("Waiting for usage", Format.Status(rows[0]).Headline);
        Assert.False(rows[0].HasData);
        Assert.Equal("0%", Format.Value(Assert.Single(rows[1].Windows), true));
    }

    [Fact] public void Old_report_ages_without_inventing_a_reset_or_refresh_time()
    {
        var report = Reading("claude", 73, At) with { Windows = [new("5h", 73, At.AddMinutes(18)), new("Week", 9, null)] };
        Assert.Equal(ProviderStatus.Ok, report.AsOf(At.AddMinutes(14)).Status);
        var stale = report.AsOf(At.AddMinutes(15));
        Assert.Equal(ProviderStatus.Stale, stale.Status); Assert.Equal(At, stale.FetchedAt);
        Assert.Equal("Last reported", Format.Status(stale).Headline);
        Assert.Equal("Week", Assert.Single(report.AsOf(At.AddMinutes(18)).Windows).Label);
        Assert.False(report.AsOf(At.AddHours(1)).HasData);
        Assert.Equal("Waiting for usage", Format.Status(report.AsOf(At.AddHours(1))).Headline);
    }

    [Fact] public void Explicit_logout_stays_visible_when_the_other_source_is_only_waiting()
    {
        var rows = ProviderView.Select([ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)], ProviderView.Normalize(null));
        Assert.Equal(["Waiting for usage", "Not signed in"], rows.Select(r => Format.Status(r).Headline));
    }

    [Fact] public void Anonymous_Claude_reports_do_not_join_different_accounts_in_a_forecast()
    {
        var h = new UsageHistory();
        h.Observe(Reading("claude", 15, At), null);
        h.Observe(ProviderUsage.Empty("claude", "Claude", ProviderStatus.Waiting), null);
        h.Observe(Reading("claude", 85, At.AddMinutes(15)), null);
        Assert.Empty(h.Samples("session"));
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void Previous_account_does_not_supply_forecasts(bool emptyBetween)
    {
        var h = new UsageHistory();
        ProviderUsage AtMinute(int offset, double used) => Reading("codex", used, At.AddMinutes(offset)) with { Windows = [new("5h", used, At.AddHours(5))] };
        h.Observe(AtMinute(0, 11), "A"); h.Observe(AtMinute(10, 50), "A");
        Assert.NotNull(Forecast.TimeToLimit(h.Samples("session"), At.AddMinutes(10), At.AddHours(5)));
        if (emptyBetween) { h.Observe(ProviderUsage.Empty("codex", "Codex", ProviderStatus.Waiting), null); Assert.Empty(h.Samples("session")); }
        h.Observe(AtMinute(20, 80), "B"); h.Observe(AtMinute(20, 80), "B");
        Assert.Equal(80, Assert.Single(h.Samples("session")).Used);
        h.Observe(AtMinute(30, 86), null); Assert.Empty(h.Samples("session"));
        h.Observe(AtMinute(40, 92), "B"); h.Observe(ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled), null);
        Assert.Empty(h.Samples("session"));
    }
}
