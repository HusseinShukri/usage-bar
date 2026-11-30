using Xunit;

namespace UsageBar.Core.Tests;

public class ParserTests
{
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
        var u = new ProviderUsage("claude", "Claude", [new("5h", 0, null), new("Week", 48, null)], ProviderStatus.Ok, DateTimeOffset.Now);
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
        // nothing used and no reset time: the countdown starts with the first use, for any limit of any provider
        Assert.Equal("waiting", Format.Reset(new UsageWindow("5h", 0, null), now)); Assert.Equal("waiting", Format.Reset(new UsageWindow("Week", 0, null, false, "weekly"), now));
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

    [Fact]
    public void Ok_has_no_status() => Assert.Equal(("", ""), Format.Status(Old));

    [Fact] public void Waiting_unavailable_and_signed_out_are_different()
    {
        ProviderUsage Row(ProviderStatus s) => ProviderUsage.Empty("codex", "Codex", s);
        Assert.Equal(("Not signed in", "Run codex"), Format.Status(Row(ProviderStatus.NotInstalled)));
        Assert.Equal("Waiting for usage", Format.Status(Row(ProviderStatus.Waiting)).Headline);
        Assert.Equal("Feed unavailable", Format.Status(Row(ProviderStatus.Unavailable)).Headline);
        Assert.Equal("Waiting", Format.NoData(Row(ProviderStatus.Waiting)));
        Assert.Equal("No feed", Format.NoData(Row(ProviderStatus.Unavailable)));
        Assert.Equal("-", Format.NoData(Row(ProviderStatus.NotInstalled)));
    }

    [Fact] public void Starts_with_no_numbers_until_the_CLI_answers()
    {
        var start = ProviderView.Starting();
        Assert.Equal(["claude", "codex"], start.Select(u => u.Id));
        Assert.All(start, u => { Assert.False(u.HasData); Assert.Equal(("Loading", ""), Format.Status(u)); });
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

    [Fact] public void Observations_use_source_time_skip_duplicates_and_trim_old_samples()
    {
        var h = new UsageHistory();
        void Add(DateTimeOffset time, double used) => h.Observe(new("codex", "Codex", [new("Week", used, null)], ProviderStatus.Ok, time), "test");
        Add(T0, 10); Add(T0.AddMinutes(1), 11); Add(T0.AddMinutes(10), 12); Add(T0.AddMinutes(10), 12);
        Assert.Equal([10d, 12d], h.Samples("weekly").Select(s => s.Used));
        Add(T0.AddHours(9), 50); Assert.Single(h.Samples("weekly"));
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
