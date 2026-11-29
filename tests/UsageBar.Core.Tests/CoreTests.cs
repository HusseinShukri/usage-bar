using Xunit;

namespace UsageBar.Core.Tests;

public class ParserTests
{
    // Shapes taken from live responses (values only, no identifiers).
    const string ClaudeJson = """{"five_hour":{"utilization":0.0,"resets_at":"2026-11-12T11:29:59.828677+00:00"},"seven_day":{"utilization":48.0,"resets_at":"2026-11-14T02:59:59.828696+00:00"},"extra_usage":{"is_enabled":false}}""";
    const string CodexJson = """{"rate_limit":{"primary_window":{"used_percent":11,"limit_window_seconds":604800,"reset_after_seconds":459421,"reset_at":1794924497}}}""";

    [Fact]
    public void Claude_reads_both_windows()
    {
        var w = UsageParsers.ParseClaude(ClaudeJson);
        Assert.Equal(["5h", "Week"], w.Select(x => x.Label));
        Assert.Equal(100, w[0].Remaining);
        Assert.Equal(52, w[1].Remaining);
        Assert.Equal(new DateTimeOffset(2026, 11, 14, 2, 59, 59, TimeSpan.Zero).Date, w[1].ResetsAt!.Value.UtcDateTime.Date);
    }

    [Fact]
    public void Claude_ignores_null_windows_and_missing_utilization() =>
        Assert.Empty(UsageParsers.ParseClaude("""{"five_hour":null,"seven_day":{"resets_at":null}}"""));

    [Fact]
    public void Codex_reads_weekly_primary_window()
    {
        var w = Assert.Single(UsageParsers.ParseCodex(CodexJson));
        Assert.Equal("Week", w.Label);
        Assert.Equal(89, w.Remaining);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1794924497), w.ResetsAt);
    }

    [Fact]
    public void Codex_orders_short_window_before_weekly()
    {
        var json = """{"rate_limit":{"primary_window":{"used_percent":5,"limit_window_seconds":604800,"reset_at":1},"secondary_window":{"used_percent":30,"limit_window_seconds":18000,"reset_at":2}}}""";
        Assert.Equal(["5h", "Week"], UsageParsers.ParseCodex(json).Select(x => x.Label));
    }

    [Theory]
    [InlineData(0, "Limit")] [InlineData(18000, "5h")] [InlineData(604800, "Week")] [InlineData(86400, "1d")] [InlineData(10800, "3h")]
    public void Window_labels(long seconds, string label) => Assert.Equal(label, UsageParsers.WindowLabel(seconds));

    [Fact]
    public void Percent_is_clamped_even_when_the_server_overshoots()
    {
        var w = new UsageWindow("5h", 140, null);
        Assert.Equal(0, w.Remaining); Assert.Equal(100, w.Used);
        Assert.Equal(100, new UsageWindow("5h", -5, null).Remaining);
    }

    [Fact]
    public void Primary_is_the_most_constrained_window()
    {
        var u = new ProviderUsage("claude", "Claude", UsageParsers.ParseClaude(ClaudeJson), ProviderStatus.Ok, DateTimeOffset.Now);
        Assert.Equal("Week", u.Primary!.Label);
    }
}

public class FormatTests
{
    [Theory]
    [InlineData(0, "now")] [InlineData(30, "<1m")] [InlineData(5 * 60, "5m")] [InlineData(134 * 60, "2h 14m")] [InlineData(50 * 3600, "2d 2h")]
    public void Duration(int seconds, string expected) => Assert.Equal(expected, Format.Duration(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Row_pieces_are_short()
    {
        var now = DateTimeOffset.Now;
        var w = new UsageWindow("Week", 48, now.AddHours(30));
        Assert.Equal("52%", Format.Value(w, true)); Assert.Equal("left", Format.Caption(true));
        Assert.Equal("48%", Format.Value(w, false)); Assert.Equal("used", Format.Caption(false));
        Assert.Equal("1d 6h", Format.Reset(w, now)); Assert.Equal("", Format.Reset(new UsageWindow("5h", 40, null), now));
        // nothing used and no reset time: the countdown starts with the first use, for any limit of any provider; also once a reset time has passed
        Assert.Equal("waiting", Format.Reset(new UsageWindow("5h", 0, null), now)); Assert.Equal("waiting", Format.Reset(new UsageWindow("Week", 0, null, false, "weekly"), now));
        Assert.Equal("waiting", Format.Reset(new UsageWindow("5h", 80, now.AddMinutes(-1)).AsOf(now), now));
        Assert.Equal("", Format.Reset(new UsageWindow("Extra", 0, null, false, "spend"), now));
    }
}

public class ForecastTextTests
{
    [Theory]
    [InlineData(0, "Out now")] [InlineData(-5, "Out now")] [InlineData(40 * 60, "Runs out in 40m")] [InlineData(25 * 3600, "Runs out in 1d 1h")] [InlineData(190 * 60, "Runs out in 3h 10m")]
    public void Reads_as_plain_words(int seconds, string expected) => Assert.Equal(expected, Format.Forecast(TimeSpan.FromSeconds(seconds)));
}

public class SizeSettingTests
{
    [Fact]
    public void Defaults_and_clamping()
    {
        var d = new BarSettings();
        Assert.Equal(0.85, d.SizeFactor); Assert.Equal(100, d.OpacityPercent); Assert.True(d.KeepOnTop); Assert.False(d.AlwaysOpen); Assert.False(d.MonoColors);
        var bad = new BarSettings { SizePercent = 400, OpacityPercent = 1 }.Normalize();
        Assert.Equal(120, bad.SizePercent); Assert.Equal(1, bad.OpacityPercent);
        Assert.Equal(0, new BarSettings { OpacityPercent = -50 }.Normalize().OpacityPercent);   // fully see-through is allowed
        Assert.Equal(100, new BarSettings { OpacityPercent = 500 }.Normalize().OpacityPercent);
        Assert.False(d.SlimIdle); Assert.False(d.DetailsOnClick);
        Assert.Equal(60, new BarSettings { SizePercent = -9 }.Normalize().SizePercent);
    }

    [Fact]
    public void New_settings_survive_a_save_and_load()
    {
        var dir = Path.Combine(Path.GetTempPath(), "usagebar-size-" + Guid.NewGuid().ToString("N")); var file = Path.Combine(dir, "s.json");
        new BarSettings { SizePercent = 70, OpacityPercent = 0, KeepOnTop = false, AlwaysOpen = true, MonoColors = true, SlimIdle = true, DetailsOnClick = true }.Save(file);
        var back = BarSettings.Load(file);
        Assert.Equal(70, back.SizePercent); Assert.Equal(0, back.OpacityPercent); Assert.True(back.SlimIdle); Assert.True(back.DetailsOnClick); Assert.False(back.KeepOnTop); Assert.True(back.AlwaysOpen); Assert.True(back.MonoColors);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void An_old_settings_file_without_the_new_fields_still_loads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "usagebar-old-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); var file = Path.Combine(dir, "s.json");
        File.WriteAllText(file, """{"IntervalMinutes":15,"ShowRemaining":false,"SizeIndex":2,"TopFraction":0.3}""");
        var s = BarSettings.Load(file);
        Assert.Equal(15, s.IntervalMinutes); Assert.False(s.ShowRemaining); Assert.Equal(85, s.SizePercent); Assert.True(s.KeepOnTop);
        Directory.Delete(dir, true);
    }
}

public class PanelLayoutTests
{
    static readonly (IReadOnlyList<Control> Controls, float Height) Layout = PanelLayout.Build(tab: 1), Custom = PanelLayout.Build(tab: 0);       // the Behavior tab and the Look tab of the one window

    [Fact]
    public void Every_expected_control_exists_once()
    {
        string[] always = ["title", "exit", "preview", "hint", "tab"];                              // on both tabs: the preview stays in view whatever is being set
        var reset = Layout.Controls.First(x => x.Id == "reset"); var refresh = Layout.Controls.First(x => x.Id == "refresh");
        var speed = Layout.Controls.First(x => x.Id == "speed");
        Assert.Equal("Reset position", reset.Label); Assert.Equal("Refresh now", refresh.Label);
        Assert.Equal(ControlKind.Button, reset.Kind); Assert.Equal(ControlKind.Button, refresh.Kind);
        Assert.Equal(refresh.Bounds.Y, reset.Bounds.Y); Assert.Equal(refresh.Bounds.W, reset.Bounds.W);
        Assert.True(refresh.Bounds.Y >= speed.Bounds.Bottom && refresh.Bounds.Right < reset.Bounds.X && reset.Bounds.Bottom < Layout.Height);
        foreach (var action in new[] { refresh, reset })
        {
            var x = action.Bounds.X + action.Bounds.W / 2;
            Assert.Equal(action.Id, PanelLayout.HitControl(Layout.Controls, x, action.Bounds.Y + 10)?.Id);
            Assert.Equal(action.Id, PanelLayout.HitControl(Layout.Controls, x, action.Bounds.Bottom - 5)?.Id);
        }
        string[] ids = ["idle", "interval", "refresh", "position", "ontop", "forecast", "fullscreen", "autostart", "reset", "speed"];
        string[] looks = ["under", "show", "colors", "size", "opacity"];
        foreach (var id in always) { Assert.Single(Layout.Controls, c => c.Id == id); Assert.Single(Custom.Controls, c => c.Id == id); }
        foreach (var id in ids) { Assert.Single(Layout.Controls, c => c.Id == id); Assert.DoesNotContain(Custom.Controls, c => c.Id == id); }
        foreach (var id in looks) { Assert.Single(Custom.Controls, c => c.Id == id); Assert.DoesNotContain(Layout.Controls, c => c.Id == id); }
        Assert.DoesNotContain(Layout.Controls.Concat(Custom.Controls), c => c.Id is "customize" or "done");     // one window: nothing leads to another
        foreach (var h in new[] { Layout.Height, PanelLayout.Build(null, null, Side.Right, 0).Height }) Assert.True(h <= 825, "a tab fits a 1080p screen at 125% without shrinking");      // (1080 - 48 for the taskbar) / 1.25 = 825 units
        var s0 = new BarSettings().Normalize(); var m0 = new SettingsModel(s0, () => false, _ => { });
        Assert.Equal(0, m0.Index("tab")); m0.SetIndex("tab", 1); Assert.Equal(1, s0.PanelTab); m0.SetIndex("tab", 7); Assert.Equal(1, m0.Tab);   // the tab is remembered; a wrong number cannot break it
        s0.PanelTab = -3; Assert.Equal(0, m0.Tab);
        foreach (var c in Custom.Controls)
        {
            Assert.True(c.Bounds.X >= PanelLayout.Pad - 0.01f && c.Bounds.Right <= PanelLayout.Width - PanelLayout.Pad + 0.01f, c.Id + " sticks out sideways");
            Assert.True(c.Bounds.Y >= 0 && c.Bounds.Bottom <= Custom.Height, c.Id + " sticks out vertically");
        }
        var preview = Custom.Controls.First(c => c.Id == "preview").Bounds;
        Assert.Equal("preview", PanelLayout.HitControl(Custom.Controls, preview.X + 30, preview.Y + 30)?.Id);
    }

    [Fact]
    public void Nothing_leaves_the_panel_and_rows_never_overlap()
    {
        foreach (var c in Layout.Controls)
        {
            Assert.True(c.Bounds.X >= 0 && c.Bounds.Right <= PanelLayout.Width, c.Id + " sticks out sideways");
            Assert.True(c.Bounds.Y >= 0 && c.Bounds.Bottom <= Layout.Height, c.Id + " sticks out vertically");
        }
        var rows = Layout.Controls.Where(c => c.Kind is not (ControlKind.Button or ControlKind.IconToggle or ControlKind.Add)).OrderBy(c => c.Bounds.Y).ToList();
        for (var i = 1; i < rows.Count; i++) Assert.True(rows[i].Bounds.Y >= rows[i - 1].Bounds.Bottom - 0.01f, rows[i].Id + " overlaps " + rows[i - 1].Id);
        // the small buttons sit beside or above the row they belong to, never on the part of it that reacts
        Area Reacts(Control c) => c.Kind is ControlKind.Slider or ControlKind.Segmented or ControlKind.Tiles ? c.Track : c.Kind is ControlKind.Title or ControlKind.Caption ? default : c.Bounds;
        foreach (var button in Layout.Controls.Where(c => c.Kind == ControlKind.Button))
            foreach (var other in Layout.Controls.Where(c => c != button))
            {
                var a = button.Bounds; var o = Reacts(other);
                Assert.False(a.X < o.Right && o.X < a.Right && a.Y < o.Bottom && o.Y < a.Bottom, button.Id + " lies on " + other.Id);
            }
        var grid = Layout.Controls.Where(c => c.Kind == ControlKind.IconToggle).ToList(); Assert.Equal(4, grid.Count);
    }

    [Fact]
    public void Hit_test_finds_the_control_under_the_point_and_nothing_on_a_title()
    {
        foreach (var c in Layout.Controls.Where(c => c.Kind is not (ControlKind.Title or ControlKind.Caption)))
        {
            var area = c.Kind is ControlKind.Slider or ControlKind.Segmented ? c.Track : c.Bounds;
            Assert.Equal(c.Id, PanelLayout.HitControl(Layout.Controls, area.X + area.W / 2, area.Y + area.H / 2)?.Id);
        }
        var title = Layout.Controls.First(c => c.Id == "title");
        Assert.Null(PanelLayout.HitControl(Layout.Controls, title.Bounds.X + 5, title.Bounds.Y + 5)?.Id);
        Assert.Null(PanelLayout.HitControl(Layout.Controls, -5, -5)?.Id);
    }

    [Fact]
    public void Slider_maps_position_to_a_snapped_clamped_value()
    {
        var size = Custom.Controls.First(c => c.Id == "size");
        Assert.Equal(60, PanelLayout.SliderValue(size, size.Track.X - 50));
        Assert.Equal(120, PanelLayout.SliderValue(size, size.Track.Right + 50));
        Assert.Equal(90, PanelLayout.SliderValue(size, size.Track.X + size.Track.W / 2));
        Assert.Equal(0, PanelLayout.SliderValue(size, size.Track.X + size.Track.W * 0.43f) % 5);
    }

    [Fact]
    public void Opacity_slider_reaches_zero_and_a_hundred()
    {
        var o = Custom.Controls.First(c => c.Id == "opacity");
        Assert.Equal(0, PanelLayout.SliderValue(o, o.Track.X - 30)); Assert.Equal(100, PanelLayout.SliderValue(o, o.Track.Right + 30));
        Assert.Equal(50, PanelLayout.SliderValue(o, o.Track.X + o.Track.W / 2));
    }

    [Fact]
    public void Segment_is_chosen_by_horizontal_position_and_clamped()
    {
        var every = Layout.Controls.First(c => c.Id == "interval");
        Assert.Equal(0, PanelLayout.SegmentAt(every, every.Track.X + 2));
        Assert.Equal(1, PanelLayout.SegmentAt(every, every.Track.X + every.Track.W * 0.3f));
        Assert.Equal(3, PanelLayout.SegmentAt(every, every.Track.Right + 40));
        Assert.Equal(0, PanelLayout.SegmentAt(every, -40));
    }
}

public class SettingsModelTests
{
    static (BarSettings S, SettingsModel M, Func<bool> Auto) Make()
    {
        var s = new BarSettings(); var auto = false;
        return (s, new SettingsModel(s, () => auto, v => auto = v), () => auto);
    }

    [Fact]
    public void Toggles_flip_the_right_setting()
    {
        var (s, m, auto) = Make();
        m.Toggle("ontop"); Assert.False(s.KeepOnTop); m.Toggle("ontop"); Assert.True(s.KeepOnTop);
        m.Toggle("forecast"); Assert.False(s.ShowForecast); m.Toggle("fullscreen"); Assert.False(s.HideInFullscreen); m.Toggle("outline"); Assert.False(s.Outline);
        Assert.False(auto()); m.Toggle("autostart"); Assert.True(auto()); Assert.True(m.Flag("autostart"));
    }

    [Fact]
    public void Sliders_and_segments_read_and_write()
    {
        var (s, m, _) = Make();
        m.SetNumber("opacity", 60); Assert.Equal(60, s.OpacityPercent); Assert.Equal(60, m.Number("opacity"));
        m.SetNumber("size", 500); Assert.Equal(120, s.SizePercent);
        m.SetIndex("show", 1); Assert.False(s.ShowRemaining); Assert.Equal(1, m.Index("show"));
        m.SetIndex("interval", 3); Assert.Equal(30, s.IntervalMinutes); Assert.Equal(3, m.Index("interval"));
        m.SetIndex("interval", 99); Assert.Equal(30, s.IntervalMinutes);
        // the four pictures: always open, gauges, slim edge, slim + click
        m.SetIndex("idle", 2); Assert.True(s.SlimIdle); Assert.False(s.DetailsOnClick); Assert.False(s.AlwaysOpen); Assert.Equal(2, m.Index("idle"));
        m.SetIndex("idle", 3); Assert.True(s.SlimIdle); Assert.True(s.DetailsOnClick); Assert.Equal(3, m.Index("idle"));
        m.SetIndex("idle", 0); Assert.True(s.AlwaysOpen); Assert.True(s.SlimIdle); Assert.Equal(0, m.Index("idle"));          // open: the resting look is kept for later
        m.SetIndex("idle", 1); Assert.False(s.AlwaysOpen); Assert.False(s.SlimIdle); Assert.False(s.DetailsOnClick); Assert.Equal(1, m.Index("idle"));
        // position: free, keep edge, fixed
        // from most free to least: any screen, this screen (the default: the drop stays on its monitor), keep edge, fixed
        // how fast it opens and closes: calm unless chosen otherwise, and a bad value in the file is put right
        Assert.Equal(0, new BarSettings().MotionSpeed); Assert.Equal(0, m.Index("speed"));
        m.SetIndex("speed", 1); Assert.Equal(1, s.MotionSpeed); m.SetIndex("speed", 2); Assert.Equal(2, m.Index("speed")); m.SetIndex("speed", 0);
        Assert.Equal(2, new BarSettings { MotionSpeed = 9 }.Normalize().MotionSpeed); Assert.Equal(0, new BarSettings { MotionSpeed = -3 }.Normalize().MotionSpeed);
        Assert.True(new BarSettings().StayOnScreen); Assert.Equal(1, m.Index("position"));
        m.SetIndex("position", 0); Assert.False(s.StayOnScreen); Assert.False(s.LockSide); Assert.Equal(0, m.Index("position"));
        m.SetIndex("position", 2); Assert.True(s.LockSide); Assert.False(s.LockPosition); Assert.Equal(2, m.Index("position"));
        m.SetIndex("position", 3); Assert.True(s.LockSide); Assert.True(s.LockPosition); Assert.Equal(3, m.Index("position"));
        m.SetIndex("position", 1); Assert.True(s.StayOnScreen); Assert.False(s.LockSide); Assert.False(s.LockPosition);
        s.LockPosition = true; Assert.Equal(3, m.Index("position"));                                                          // an old file with only "lock position" on shows as fixed
        var Layout = PanelLayout.Build(tab: 1);
        var tiles = Layout.Controls.First(c => c.Id == "idle"); Assert.Equal(ControlKind.Tiles, tiles.Kind);
        Assert.Equal("idle", PanelLayout.HitControl(Layout.Controls, tiles.Track.X + 5, tiles.Track.Y + 5)?.Id); Assert.Equal(3, PanelLayout.SegmentAt(tiles, tiles.Track.Right - 5));
        var every = Layout.Controls.First(c => c.Id == "interval").Track;
        Assert.Equal(PanelLayout.Inner, every.W);             // all four clock tiles fill the row
        m.SetNumber("opacity", 0); Assert.Equal(0, s.OpacityPercent); m.SetNumber("opacity", 60);
        Assert.Equal("60%", m.Display(PanelLayout.Build().Controls.First(c => c.Id == "opacity")));
    }
}

public class StatusTextTests
{
    static readonly ProviderUsage Old = new("claude", "Claude", [new UsageWindow("5h", 3, null)], ProviderStatus.Ok, new DateTimeOffset(2026, 11, 12, 8, 43, 0, TimeSpan.Zero));
    static string Local(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm");

    [Fact]
    public void Ok_has_no_status() => Assert.Equal(("", ""), Format.Status(Old));

    [Fact]
    public void Rate_limit_is_short_with_the_age()
    {
        var merged = ProviderUsage.Merge(Old, ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "Rate limited"));
        Assert.Equal(($"Rate limited · {Local(Old.FetchedAt!.Value)}", ""), Format.Status(merged));
        Assert.Equal(("Rate limited", "Trying again"), Format.Status(ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "Rate limited")));
    }

    [Fact]
    public void Offline_and_expired_say_what_to_do()
    {
        Assert.StartsWith("Offline · ", Format.Status(ProviderUsage.Merge(Old, ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "No connection"))).Headline);
        var expired = Format.Status(ProviderUsage.Merge(Old, ProviderUsage.Empty("claude", "Claude", ProviderStatus.TokenExpired, "Token expired")));
        Assert.StartsWith("Token expired · ", expired.Headline); Assert.Equal("Run claude", expired.Hint);
        Assert.Equal(("Token expired", "Run codex"), Format.Status(ProviderUsage.Empty("codex", "Codex", ProviderStatus.TokenExpired, "Token expired")));
        Assert.Equal(("Not signed in", "Run codex"), Format.Status(ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)));
    }
}

public class MergeTests
{
    static ProviderUsage Good(double used) => new("claude", "Claude", [new UsageWindow("5h", used, null)], ProviderStatus.Ok, DateTimeOffset.Now);

    [Fact]
    public void Failed_refresh_keeps_last_numbers_and_marks_them_stale()
    {
        var merged = ProviderUsage.Merge(Good(20), ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "No connection"));
        Assert.Equal(ProviderStatus.Stale, merged.Status);
        Assert.Equal(80, merged.Primary!.Remaining);
    }

    [Fact]
    public void Fresh_data_replaces_old() => Assert.Equal(70, ProviderUsage.Merge(Good(20), Good(30)).Primary!.Remaining);

    [Fact]
    public void Failure_with_nothing_cached_stays_empty()
    {
        var merged = ProviderUsage.Merge(null, ProviderUsage.Empty("claude", "Claude", ProviderStatus.SignInNeeded));
        Assert.False(merged.HasData); Assert.Equal(ProviderStatus.SignInNeeded, merged.Status);
    }
}

public class StorageTests
{
    static string Temp() => Path.Combine(Path.GetTempPath(), "usagebar-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Settings_round_trip_and_normalize()
    {
        var dir = Temp(); var file = Path.Combine(dir, "settings.json");
        new BarSettings { IntervalMinutes = 15, ShowRemaining = false, TopFraction = 0.2 }.Save(file);
        var s = BarSettings.Load(file);
        Assert.Equal(15, s.IntervalMinutes); Assert.False(s.ShowRemaining); Assert.Equal(0.2, s.TopFraction);
        File.WriteAllText(file, """{"IntervalMinutes":7,"TopFraction":9}""");
        s = BarSettings.Load(file);
        Assert.Equal(5, s.IntervalMinutes); Assert.Equal(1, s.TopFraction);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Corrupt_or_missing_settings_give_defaults()
    {
        var file = Path.Combine(Temp(), "none.json");
        Assert.Equal(5, BarSettings.Load(file).IntervalMinutes);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, "{not json");
        Assert.True(BarSettings.Load(file).ShowRemaining);
        Directory.Delete(Path.GetDirectoryName(file)!, true);
    }

    [Fact]
    public void Cache_round_trip_and_corrupt_cache()
    {
        var dir = Temp(); var file = Path.Combine(dir, "cache.json");
        var u = new ProviderUsage("codex", "Codex", [new UsageWindow("Week", 11, DateTimeOffset.FromUnixTimeSeconds(1794924497))], ProviderStatus.Ok, DateTimeOffset.Now);
        UsageCache.Save(file, [u]);
        var back = Assert.Single(UsageCache.Load(file));
        Assert.Equal(89, back.Primary!.Remaining); Assert.Equal(ProviderStatus.Ok, back.Status);
        File.WriteAllText(file, "garbage");
        Assert.Empty(UsageCache.Load(file));
        Directory.Delete(dir, true);
    }
}

public class ServiceTests : IDisposable
{
    readonly List<string> _dirs = [];
    public void Dispose() { foreach (var d in _dirs) Directory.Delete(d, true); }

    sealed class FakeHttp(Func<string, HttpResult> reply) : IUsageHttp
    {
        public List<(string Url, IReadOnlyDictionary<string, string> Headers)> Calls = [];
        public Task<HttpResult> GetAsync(string url, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
        { Calls.Add((url, headers)); return Task.FromResult(reply(url)); }
    }

    (string Claude, string Codex, string Dir) Creds(bool claude = true, bool codex = true)
    {
        var dir = Path.Combine(Path.GetTempPath(), "usagebar-creds-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); _dirs.Add(dir);
        var c = Path.Combine(dir, "claude.json"); var x = Path.Combine(dir, "codex.json");
        if (claude) File.WriteAllText(c, """{"claudeAiOauth":{"accessToken":"CLAUDE-TOKEN","refreshToken":"R"}}""");
        if (codex) File.WriteAllText(x, """{"tokens":{"access_token":"CODEX-TOKEN","account_id":"acct-1","refresh_token":"R"}}""");
        return (c, x, dir);
    }

    const string ClaudeBody = """{"five_hour":{"utilization":10,"resets_at":null},"seven_day":{"utilization":48,"resets_at":null}}""";
    const string CodexBody = """{"rate_limit":{"primary_window":{"used_percent":11,"limit_window_seconds":604800,"reset_at":1794924497}}}""";

    [Fact]
    public async Task Fetches_both_with_the_right_headers()
    {
        var (c, x, _) = Creds();
        var http = new FakeHttp(url => new HttpResult(200, url == UsageService.ClaudeUrl ? ClaudeBody : CodexBody));
        var all = await new UsageService(http, c, x).FetchAllAsync(ct: TestContext.Current.CancellationToken);
        Assert.All(all, u => Assert.Equal(ProviderStatus.Ok, u.Status));
        var claude = http.Calls.Single(k => k.Url == UsageService.ClaudeUrl).Headers;
        Assert.Equal("Bearer CLAUDE-TOKEN", claude["Authorization"]); Assert.Equal("oauth-2025-04-20", claude["anthropic-beta"]);
        var codex = http.Calls.Single(k => k.Url == UsageService.CodexUrl).Headers;
        Assert.Equal("Bearer CODEX-TOKEN", codex["Authorization"]); Assert.Equal("acct-1", codex["ChatGPT-Account-Id"]);
    }

    [Fact]
    public async Task Missing_login_is_not_installed_and_makes_no_request()
    {
        var (c, x, _) = Creds(claude: false, codex: false);
        var http = new FakeHttp(_ => new HttpResult(200, "{}"));
        var all = await new UsageService(http, c, x).FetchAllAsync(ct: TestContext.Current.CancellationToken);
        Assert.All(all, u => Assert.Equal(ProviderStatus.NotInstalled, u.Status));
        Assert.Empty(http.Calls);
    }

    [Theory]
    [InlineData(401, ProviderStatus.SignInNeeded)] [InlineData(403, ProviderStatus.SignInNeeded)]
    [InlineData(500, ProviderStatus.Offline)] [InlineData(0, ProviderStatus.Offline)] [InlineData(429, ProviderStatus.Offline)]
    public async Task Http_failures_map_to_status(int status, ProviderStatus expected)
    {
        var (c, x, _) = Creds();
        var u = await new UsageService(new FakeHttp(_ => new HttpResult(status, null)), c, x).FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(expected, u.Status);
    }

    [Fact]
    public async Task Garbage_body_is_offline_not_a_crash()
    {
        var (c, x, _) = Creds();
        var u = await new UsageService(new FakeHttp(_ => new HttpResult(200, "<html>")), c, x).FetchCodexAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(ProviderStatus.Offline, u.Status);
    }

    [Fact]
    public async Task Tokens_never_appear_in_results()
    {
        var (c, x, _) = Creds();
        var all = await new UsageService(new FakeHttp(_ => new HttpResult(401, null)), c, x).FetchAllAsync(ct: TestContext.Current.CancellationToken);
        var text = System.Text.Json.JsonSerializer.Serialize(all);
        Assert.DoesNotContain("TOKEN", text);
    }
}

public class ResilienceTests : IDisposable
{
    readonly List<string> _dirs = [];
    public void Dispose() { foreach (var d in _dirs) Directory.Delete(d, true); }

    static readonly DateTimeOffset T0 = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);

    sealed class FakeHttp(Func<HttpResult> reply) : IUsageHttp
    {
        public int Calls;
        public Task<HttpResult> GetAsync(string url, IReadOnlyDictionary<string, string> headers, CancellationToken ct) { Calls++; return Task.FromResult(reply()); }
    }

    static string Jwt(DateTimeOffset exp)
    {
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return B64("""{"alg":"none"}""") + "." + B64($$$"""{"exp":{{{exp.ToUnixTimeSeconds()}}}}""") + ".sig";
    }

    (string C, string X) Files(DateTimeOffset claudeExpiry, DateTimeOffset codexExpiry)
    {
        var dir = Path.Combine(Path.GetTempPath(), "usagebar-res-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "c.json"), $$$"""{"claudeAiOauth":{"accessToken":"T","expiresAt":{{{claudeExpiry.ToUnixTimeMilliseconds()}}}}}""");
        File.WriteAllText(Path.Combine(dir, "x.json"), $$$"""{"tokens":{"access_token":"{{{Jwt(codexExpiry)}}}","account_id":"a"}}""");
        return (Path.Combine(dir, "c.json"), Path.Combine(dir, "x.json"));
    }

    const string ClaudeBody = """{"five_hour":{"utilization":10,"resets_at":null}}""";

    [Fact]
    public async Task Expired_tokens_make_no_request()
    {
        var (c, x) = Files(T0.AddMinutes(-5), T0.AddMinutes(-5));
        var http = new FakeHttp(() => new HttpResult(200, ClaudeBody));
        var all = await new UsageService(http, c, x, () => T0).FetchAllAsync(ct: TestContext.Current.CancellationToken);
        Assert.All(all, u => Assert.Equal(ProviderStatus.TokenExpired, u.Status));
        Assert.Equal(0, http.Calls);
    }

    [Fact]
    public async Task Valid_tokens_are_used()
    {
        var (c, x) = Files(T0.AddHours(2), T0.AddHours(2));
        var http = new FakeHttp(() => new HttpResult(200, ClaudeBody));
        var u = await new UsageService(http, c, x, () => T0).FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(ProviderStatus.Ok, u.Status); Assert.Equal(1, http.Calls);
    }

    [Fact]
    public async Task Rate_limit_honours_retry_after_and_blocks_further_requests()
    {
        var (c, x) = Files(T0.AddHours(2), T0.AddHours(2)); var now = T0;
        var http = new FakeHttp(() => new HttpResult(429, null, TimeSpan.FromMinutes(3)));
        var svc = new UsageService(http, c, x, () => now);
        var first = await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal("Rate limited", first.Message); Assert.Equal(TimeSpan.FromMinutes(3), first.RetryIn);
        now = T0.AddMinutes(1);
        var second = await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(1, http.Calls); Assert.Equal(TimeSpan.FromMinutes(2), second.RetryIn);
        now = T0.AddMinutes(3).AddSeconds(1);
        await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, http.Calls);
    }

    [Fact]
    public void A_first_run_shows_loading_and_then_why_it_has_no_numbers()
    {
        // nothing saved: both providers are "Loading", not a blank bar; saved numbers are kept as they are
        var start = ProviderView.Starting([]);
        Assert.Equal(["claude", "codex"], start.Select(u => u.Id)); Assert.All(start, u => Assert.Equal(ProviderStatus.Loading, u.Status));
        Assert.Equal(2, ProviderView.Select(start, ProviderView.Normalize(null)).Count);
        var saved = new ProviderUsage("claude", "Claude", [new UsageWindow("5h", 3, null)], ProviderStatus.Ok, T0);
        var kept = ProviderView.Starting([saved]); Assert.Same(saved, kept[0]); Assert.Equal(ProviderStatus.Loading, kept[1].Status);
        Assert.Equal(("Loading", ""), Format.Status(start[0])); Assert.Equal("Loading", Format.NoData(start[0]));
        // the first answer replaces it, whatever it is, and the small view names the reason
        var expired = ProviderUsage.Merge(start[0], ProviderUsage.Empty("claude", "Claude", ProviderStatus.TokenExpired, "Token expired"));
        Assert.Equal(ProviderStatus.TokenExpired, expired.Status); Assert.Equal("Sign in", Format.NoData(expired));
        Assert.Equal("Waiting", Format.NoData(ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "Rate limited")));
        Assert.Equal("Offline", Format.NoData(ProviderUsage.Empty("claude", "Claude", ProviderStatus.Offline, "No connection")));
        Assert.Equal("-", Format.NoData(ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled)));
    }

    [Fact]
    public async Task First_failure_is_retried_after_15_seconds_and_a_cooldown_is_capped_at_15_minutes()
    {
        var (c, x) = Files(T0.AddHours(2), T0.AddHours(2));
        var plain = await new UsageService(new FakeHttp(() => new HttpResult(429, null)), c, x, () => T0).FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromSeconds(15), plain.RetryIn);
        var huge = await new UsageService(new FakeHttp(() => new HttpResult(429, null, TimeSpan.FromHours(5))), c, x, () => T0).FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromMinutes(15), huge.RetryIn);
    }

    [Fact]
    public async Task Repeated_failures_back_off_15_seconds_then_1_2_4_8_minutes_and_success_resets()
    {
        var (c, x) = Files(T0.AddHours(10), T0.AddHours(10)); var now = T0; var status = 429;
        var http = new FakeHttp(() => new HttpResult(status, status == 200 ? ClaudeBody : null, TimeSpan.Zero)); // Claude sends Retry-After: 0 while limited
        var svc = new UsageService(http, c, x, () => now);
        var waits = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            waits.Add((await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken)).RetryIn!.Value.TotalMinutes);
            now += TimeSpan.FromMinutes(20);
        }
        Assert.Equal([0.25, 1d, 2d, 4d, 8d, 15d], waits);
        status = 200; await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        status = 429; now += TimeSpan.FromMinutes(20);
        Assert.Equal(0.25, (await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken)).RetryIn!.Value.TotalMinutes);
    }

    [Fact]
    public async Task Manual_refresh_skips_cooldown_only_after_a_minute()
    {
        var (c, x) = Files(T0.AddHours(2), T0.AddHours(2)); var now = T0;
        var http = new FakeHttp(() => new HttpResult(429, null, TimeSpan.FromMinutes(10)));
        var svc = new UsageService(http, c, x, () => now);
        await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        now = T0.AddSeconds(20); await svc.FetchClaudeAsync(force: true, ct: TestContext.Current.CancellationToken);
        Assert.Equal(1, http.Calls);
        now = T0.AddSeconds(61); await svc.FetchClaudeAsync(force: true, ct: TestContext.Current.CancellationToken);
        Assert.Equal(2, http.Calls);
    }

    [Fact]
    public async Task Success_clears_the_cooldown()
    {
        var (c, x) = Files(T0.AddHours(2), T0.AddHours(2)); var now = T0; var status = 429;
        var http = new FakeHttp(() => new HttpResult(status, status == 200 ? ClaudeBody : null));
        var svc = new UsageService(http, c, x, () => now);
        await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken);
        status = 200; now = T0.AddMinutes(2);
        Assert.Equal(ProviderStatus.Ok, (await svc.FetchClaudeAsync(ct: TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public void Jwt_expiry_reads_exp_and_survives_garbage()
    {
        Assert.Equal(T0, UsageService.JwtExpiry(Jwt(T0)));
        Assert.Null(UsageService.JwtExpiry("not-a-jwt")); Assert.Null(UsageService.JwtExpiry("a.!!!.c"));
    }

    [Fact]
    public void A_window_that_has_reset_shows_approx_zero()
    {
        var w = new UsageWindow("5h", 80, T0.AddMinutes(-1)).AsOf(T0);
        Assert.Equal(0, w.Used); Assert.True(w.Approx); Assert.Null(w.ResetsAt);
        var still = new UsageWindow("5h", 80, T0.AddMinutes(5)).AsOf(T0);
        Assert.Equal(80, still.Used); Assert.False(still.Approx);
        Assert.Equal("≈100%", Format.Value(w, true));
    }
}

public class ForecastTests
{
    static readonly DateTimeOffset T0 = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);
    static Sample S(int minutes, double used) => new(T0.AddMinutes(minutes), used);

    [Fact]
    public void Steady_pace_gives_time_to_limit()
    {
        // 10 percent per hour, now at 50 percent: 5 hours left.
        var eta = Forecast.TimeToLimit([S(0, 40), S(30, 45), S(60, 50)], T0.AddMinutes(60), null);
        Assert.Equal(5, eta!.Value.TotalHours, 0.01);
    }

    [Fact] public void Too_little_history_gives_nothing() => Assert.Null(Forecast.TimeToLimit([S(0, 10), S(5, 12)], T0.AddMinutes(5), null));
    [Fact] public void No_growth_gives_nothing() => Assert.Null(Forecast.TimeToLimit([S(0, 40), S(30, 40), S(60, 40)], T0.AddMinutes(60), null));

    [Fact]
    public void A_reset_starts_a_new_run()
    {
        // Used fell from 90 to 5: only the samples after the drop count.
        var eta = Forecast.TimeToLimit([S(0, 80), S(10, 90), S(20, 5), S(40, 15), S(60, 25)], T0.AddMinutes(60), null);
        Assert.Equal(2.5, eta!.Value.TotalHours, 0.05);
    }

    [Fact]
    public void Hidden_when_the_window_resets_first()
    {
        Assert.Null(Forecast.TimeToLimit([S(0, 40), S(30, 45), S(60, 50)], T0.AddMinutes(60), T0.AddHours(2)));
        Assert.NotNull(Forecast.TimeToLimit([S(0, 40), S(30, 45), S(60, 50)], T0.AddMinutes(60), T0.AddHours(9)));
    }

    [Fact]
    public void History_records_trims_and_round_trips()
    {
        var h = new UsageHistory();
        var u = new ProviderUsage("claude", "Claude", [new UsageWindow("Week", 10, null)], ProviderStatus.Ok, T0);
        h.Add([u], T0); h.Add([u], T0.AddMinutes(1));           // too soon: skipped
        h.Add([u with { Windows = [new UsageWindow("Week", 12, null)] }], T0.AddMinutes(10));
        Assert.Equal(2, h.Samples("claude", "Week").Count);
        h.Add([u], T0.AddHours(9));                              // old samples fall off
        Assert.Single(h.Samples("claude", "Week"));
        var file = Path.Combine(Path.GetTempPath(), "usagebar-hist-" + Guid.NewGuid().ToString("N") + ".json");
        h.Save(file); Assert.Single(UsageHistory.Load(file).Samples("claude", "Week")); File.Delete(file);
        Assert.Empty(UsageHistory.Load(file).Samples("claude", "Week"));
    }
}

public class HoverTests
{
    static readonly DateTimeOffset T0 = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Opens_at_once_and_closes_only_after_the_grace_period()
    {
        var h = new HoverTracker(TimeSpan.FromMilliseconds(350));
        Assert.False(h.Update(false, T0));
        Assert.True(h.Update(true, T0.AddMilliseconds(10)));
        Assert.True(h.Update(false, T0.AddMilliseconds(100)));   // just left: still open
        Assert.True(h.Update(false, T0.AddMilliseconds(400)));   // 300 ms away: still open
        Assert.False(h.Update(false, T0.AddMilliseconds(460)));  // 360 ms away: closed
    }

    [Fact]
    public void Coming_back_inside_cancels_the_close()
    {
        var h = new HoverTracker(TimeSpan.FromMilliseconds(350));
        h.Update(true, T0); h.Update(false, T0.AddMilliseconds(100));
        Assert.True(h.Update(true, T0.AddMilliseconds(300)));
        Assert.True(h.Update(false, T0.AddMilliseconds(500)));   // the grace period restarts from the new exit
        Assert.True(h.Update(false, T0.AddMilliseconds(800)));
        Assert.False(h.Update(false, T0.AddMilliseconds(860)));
    }

    [Fact]
    public void Staying_inside_never_closes()
    {
        var h = new HoverTracker(TimeSpan.FromMilliseconds(350));
        for (var i = 0; i < 100; i++) Assert.True(h.Update(true, T0.AddSeconds(i)));
    }
}

public class FullscreenTests
{
    static readonly Box Monitor = new(0, 0, 2560, 1440);

    [Fact] public void A_borderless_window_over_the_whole_monitor_is_fullscreen() => Assert.True(Fullscreen.Covers(Monitor, Monitor, "UnrealWindow"));
    [Fact] public void A_window_slightly_larger_than_the_monitor_still_counts() => Assert.True(Fullscreen.Covers(new Box(-8, -8, 2568, 1448), Monitor, "Chrome_WidgetWin_1"));
    [Fact] public void A_maximized_window_stops_at_the_taskbar_so_it_does_not_count() => Assert.False(Fullscreen.Covers(new Box(0, 0, 2560, 1392), Monitor, "Chrome_WidgetWin_1"));
    [Fact] public void A_normal_sized_window_does_not_count() => Assert.False(Fullscreen.Covers(new Box(300, 200, 1500, 900), Monitor, "Notepad"));

    [Theory]
    [InlineData("Progman")] [InlineData("WorkerW")] [InlineData("Shell_TrayWnd")] [InlineData("Shell_SecondaryTrayWnd")]
    public void The_desktop_and_taskbar_never_count(string cls) => Assert.False(Fullscreen.Covers(Monitor, Monitor, cls));

    [Fact] public void A_second_monitor_is_judged_on_its_own_bounds() =>
        Assert.True(Fullscreen.Covers(new Box(2560, 0, 4480, 1080), new Box(2560, 0, 4480, 1080), "Game"));
}
