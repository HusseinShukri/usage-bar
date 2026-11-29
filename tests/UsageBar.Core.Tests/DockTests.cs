using Xunit;

namespace UsageBar.Core.Tests;

public class DockTests
{
    private static readonly Box Mon = new(0, 0, 2048, 1152);
    private static Box WorkWithTaskbar(Side s) => s switch
    {
        Side.Bottom => new Box(0, 0, 2048, 1104), Side.Top => new Box(0, 48, 2048, 1152),
        Side.Left => new Box(60, 0, 2048, 1152), _ => new Box(0, 0, 1988, 1152),
    };

    [Theory]
    [InlineData(Side.Bottom, Sides.Bottom)] [InlineData(Side.Top, Sides.Top)] [InlineData(Side.Left, Sides.Left)] [InlineData(Side.Right, Sides.Right)]
    public void Taskbar_edge_is_found_from_the_work_area(Side taskbar, Sides expected) =>
        Assert.Equal(expected, DockPlanner.Blocked(Mon, WorkWithTaskbar(taskbar)));

    [Fact] public void No_taskbar_blocks_nothing_and_extra_edge_is_added()
    {
        Assert.Equal(Sides.None, DockPlanner.Blocked(Mon, Mon));
        Assert.Equal(Sides.Bottom, DockPlanner.Blocked(Mon, Mon, Sides.Bottom));   // auto-hiding taskbar: work area unchanged, edge passed in
    }

    [Theory]
    [InlineData(Side.Right, Side.Right)] [InlineData(Side.Left, Side.Left)] [InlineData(Side.Top, Side.Top)] [InlineData(Side.Bottom, Side.Bottom)]
    public void Assigned_side_is_kept_while_free(Side assigned, Side expected) => Assert.Equal(expected, DockPlanner.Effective(assigned, Sides.None));

    [Fact] public void Every_assigned_and_blocked_combination_gives_a_free_side()
    {
        foreach (Side assigned in Enum.GetValues<Side>())
            foreach (Side blocked in Enum.GetValues<Side>())
            {
                var eff = DockPlanner.Effective(assigned, blocked.Flag());
                Assert.NotEqual(blocked, eff);
                if (assigned != blocked) Assert.Equal(assigned, eff);
            }
    }

    [Theory]
    [InlineData(Side.Right, Side.Right, Side.Left)] [InlineData(Side.Left, Side.Left, Side.Right)]
    [InlineData(Side.Top, Side.Top, Side.Bottom)] [InlineData(Side.Bottom, Side.Bottom, Side.Top)]
    public void Fallback_is_deterministic_and_assigned_side_returns_when_free(Side assigned, Side blocked, Side fallback)
    {
        Assert.Equal(fallback, DockPlanner.Effective(assigned, blocked.Flag()));
        Assert.Equal(assigned, DockPlanner.Effective(assigned, Sides.None));   // blocker gone: back to the assigned side
    }

    [Fact] public void Two_blocked_sides_still_find_a_free_one_and_all_blocked_stays_reachable()
    {
        Assert.Equal(Side.Top, DockPlanner.Effective(Side.Right, Sides.Right | Sides.Left));
        Assert.Equal(Side.Right, DockPlanner.Effective(Side.Right, Sides.All));   // never lose the bar
    }

    [Fact] public void Right_and_left_windows_hug_the_monitor_edge_and_stay_on_the_screen()
    {
        var work = WorkWithTaskbar(Side.Bottom);
        var r = DockGeometry.Place(Side.Right, 0.5, Mon, work, 351, 311, 311);
        Assert.Equal(2048, r.Right); Assert.Equal(351, r.Right - r.Left); Assert.Equal((1104 - 311) / 2, r.Top);
        var l = DockGeometry.Place(Side.Left, 0.5, Mon, work, 351, 311, 311);
        Assert.Equal(0, l.Left); Assert.Equal(r.Top, l.Top);
        var top = DockGeometry.Place(Side.Right, 0, Mon, work, 351, 311, 311); Assert.Equal(0, top.Top);
        var bot = DockGeometry.Place(Side.Right, 1, Mon, work, 351, 311, 311); Assert.Equal(1104 - 311, bot.Top); Assert.True(bot.Bottom <= 1104);
    }

    [Fact] public void Top_and_bottom_windows_hug_the_edge_and_use_the_work_range_along_it()
    {
        var work = WorkWithTaskbar(Side.Left);                      // taskbar on the left: top/bottom bars start right of it
        var t = DockGeometry.Place(Side.Top, 0, Mon, work, 215, 460, 460);
        Assert.Equal(0, t.Top); Assert.Equal(60, t.Left); Assert.Equal(215, t.Bottom - t.Top);
        var b = DockGeometry.Place(Side.Bottom, 1, Mon, work, 215, 460, 460);
        Assert.Equal(1152, b.Bottom); Assert.Equal(2048, b.Right);
    }

    [Fact] public void A_smaller_canvas_stays_centred_on_the_full_size_bar()
    {
        var full = DockGeometry.Place(Side.Right, 0.3, Mon, Mon, 351, 311, 311);
        var sliver = DockGeometry.Place(Side.Right, 0.3, Mon, Mon, 30, 91, 311);
        Assert.True(Math.Abs((full.Top + 311 / 2.0) - (sliver.Top + 91 / 2.0)) <= 1);
        Assert.Equal(2048, sliver.Right);
    }

    [Fact] public void Bigger_than_the_screen_or_bad_numbers_do_not_throw_or_leave_the_monitor()
    {
        var r = DockGeometry.Place(Side.Right, double.NaN, Mon, Mon, 351, 5000, 5000);
        Assert.Equal(0, r.Top);
        var s = DockGeometry.Place(Side.Top, 7, Mon, Mon, 100, 300, 300); Assert.True(s.Right <= 2048 && s.Left >= 0);
    }

    [Fact] public void Along_round_trips_through_place()
    {
        foreach (var a in new[] { 0.0, 0.25, 0.5, 0.9, 1.0 })
        {
            var r = DockGeometry.Place(Side.Right, a, Mon, Mon, 351, 311, 311);
            var back = DockGeometry.AlongFor(Side.Right, (r.Top + r.Bottom) / 2, Mon, 311);
            Assert.Equal(a, back, 2);
        }
    }

    [Fact] public void Nearest_free_edge_ignores_blocked_sides()
    {
        Assert.Equal(Side.Top, DockGeometry.NearestFree(1000, 40, Mon, Sides.All));
        Assert.Equal(Side.Left, DockGeometry.NearestFree(1000, 1140, Mon, Sides.Right | Sides.Top | Sides.Left));   // bottom is closest to the point but blocked, so it is never offered
        Assert.Equal(Side.Left, DockGeometry.NearestFree(50, 1140, Mon, Sides.Left | Sides.Top | Sides.Right));       // bottom (taskbar) is not offered even if nearest
        Assert.Null(DockGeometry.NearestFree(10, 10, Mon, Sides.None));
    }

    [Fact] public void Settings_default_is_right_and_old_files_load_as_right()
    {
        Assert.Equal(Side.Right, new BarSettings().Side); Assert.False(new BarSettings().LockSide);
        var file = Path.Combine(Path.GetTempPath(), "ub-old-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{ \"SizePercent\": 90, \"TopFraction\": 0.2 }");
        try { var s = BarSettings.Load(file); Assert.Equal(Side.Right, s.Side); Assert.Equal(0.2, s.TopFraction, 3); Assert.Equal(90, s.SizePercent); }
        finally { File.Delete(file); }
    }

    [Fact] public void Settings_keep_side_and_lock_and_fix_garbage()
    {
        var file = Path.Combine(Path.GetTempPath(), "ub-side-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new BarSettings { Side = Side.Left, LockSide = true }.Save(file);
            var s = BarSettings.Load(file); Assert.Equal(Side.Left, s.Side); Assert.True(s.LockSide);
            File.WriteAllText(file, "{ \"Side\": 99 }"); Assert.Equal(Side.Right, BarSettings.Load(file).Side);
        }
        finally { File.Delete(file); }
    }

    [Fact] public void Keep_edge_is_a_position_choice_in_the_panel()
    {
        var s = new BarSettings(); var m = new SettingsModel(s, () => false, _ => { });
        Assert.Contains(PanelLayout.Build(tab: 1).Controls, c => c.Id == "position");
        Assert.False(s.LockSide); m.SetIndex("position", 2); Assert.True(s.LockSide); Assert.False(s.LockPosition); Assert.Equal(2, m.Index("position"));
    }

    // ---- several monitors ----

    static readonly Box Main = new(0, 0, 2560, 1440), MainWork = new(0, 0, 2560, 1380), Second = new(2560, 121, 4480, 1321), SecondWork = new(2560, 121, 4480, 1261);

    [Fact]
    public void A_seam_is_probed_just_beyond_the_edge_and_opening_it_moves_only_that_wall()
    {
        Assert.Equal((2567, 500), Seams.Probe(Side.Right, 2400, 500, Main)); Assert.Equal((-8, 500), Seams.Probe(Side.Left, 100, 500, Main));
        Assert.Equal((300, -8), Seams.Probe(Side.Top, 300, 40, Main)); Assert.Equal((300, 1447), Seams.Probe(Side.Bottom, 300, 1300, Main));
        Assert.Equal(new Box(0, 0, 4480, 1380), Seams.Extend(MainWork, Side.Right, SecondWork));          // top and bottom walls stay the main monitor's
        Assert.Equal(new Box(0, 121, 4480, 1261), Seams.Extend(SecondWork, Side.Left, MainWork));
        Assert.Equal(MainWork, Seams.Extend(MainWork, Side.Left, SecondWork));                             // a neighbour on the other side changes nothing
        Assert.Equal((3520, 721), Seams.Centre(Second));
    }

    [Fact]
    public void A_throw_passes_through_an_open_side_and_splashes_into_the_far_edge_of_the_neighbour()
    {
        // on the main monitor, thrown hard to the right, level with the second monitor: the right side is open and not a place to dock
        var drop = new DropPhysics { X = 2300, Y = 600, Vx = 6000, Vy = 0, Radius = 30 };
        var crossed = false;
        for (var i = 0; i < 400; i++)
        {
            var onMain = drop.X < 2560;
            var walls = onMain ? Seams.Extend(MainWork, Side.Right, SecondWork) : Seams.Extend(SecondWork, Side.Left, MainWork);
            var free = onMain ? Sides.Left | Sides.Top : Sides.Top | Sides.Right;              // each monitor's taskbar is at its bottom; the seam is not free
            var e = drop.Step(1 / 60.0, walls, free);
            crossed |= drop.X > 2560 + 30;
            if (e == DropEvent.Splash) { Assert.True(crossed); Assert.Equal(Side.Right, drop.HitSide); Assert.Equal(4480 - 30, drop.X, 3); return; }
            Assert.NotEqual(DropEvent.Rest, e);
        }
        Assert.Fail("the drop never reached the far edge");
    }

    [Fact]
    public void The_saved_monitor_is_both_coordinates_or_none()
    {
        Assert.Null(new BarSettings { ScreenX = 100 }.Normalize().ScreenX); Assert.Null(new BarSettings { ScreenY = 100 }.Normalize().ScreenY);
        var kept = new BarSettings { ScreenX = 3520, ScreenY = 721 }.Normalize(); Assert.Equal((3520, 721), (kept.ScreenX, kept.ScreenY));
        Assert.Null(new BarSettings().ScreenX);                                                 // an old file: the main monitor
    }
}
