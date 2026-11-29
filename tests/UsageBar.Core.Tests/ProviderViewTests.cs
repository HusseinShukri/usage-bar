using Xunit;

namespace UsageBar.Core.Tests;

public class ProviderViewTests
{
    static UsageWindow W(string key, string label, double used) => new(label, used, null, false, key);
    static ProviderUsage Claude(params UsageWindow[] w) => new("claude", "Claude", w, ProviderStatus.Ok, DateTimeOffset.UnixEpoch);
    static ProviderUsage Codex(params UsageWindow[] w) => new("codex", "Codex", w, ProviderStatus.Ok, DateTimeOffset.UnixEpoch);
    static readonly UsageWindow S = W("session", "5h", 10), Wk = W("weekly", "Week", 60), Fa = W("weekly:fable", "Fable", 30);
    static List<ProviderPref> Prefs(params ProviderPref[] p) => ProviderView.Normalize([.. p]);
    // the tallest row of a bar, open and closed (the bar itself sizes each row on its own)
    static float RowUnits(IReadOnlyList<ProviderUsage> rows, bool text = true) => rows.Max(r => ProviderView.RowUnits(r, text));
    static float ClosedRowUnits(IReadOnlyList<ProviderUsage> rows, bool text = true) => rows.Max(r => ProviderView.ClosedRowUnits(r, text));

    [Fact] public void Old_settings_file_gives_both_providers_in_the_built_in_order_all_limits_shown()
    {
        var file = Path.Combine(Path.GetTempPath(), "ub-set-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, """{"OpacityPercent":80,"SizePercent":85,"SlimIdle":true}""");
        try
        {
            var s = BarSettings.Load(file);
            Assert.Equal(["claude", "codex"], s.Providers.Select(p => p.Id)); Assert.All(s.Providers, p => { Assert.True(p.Enabled); Assert.Empty(p.Hidden); });
            Assert.True(s.SlimIdle);
            var rows = ProviderView.Select([Codex(Wk), Claude(S, Wk, Fa)], s.Providers);
            Assert.Equal(["claude", "codex"], rows.Select(r => r.Id)); Assert.Equal(3, rows[0].Shown.Count);
        }
        finally { File.Delete(file); }
    }

    [Fact] public void Preferences_survive_a_save_and_load()
    {
        var file = Path.Combine(Path.GetTempPath(), "ub-set-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new BarSettings().Normalize();
            ProviderView.MoveTo(s.Providers, "codex", 0); ProviderView.ToggleProvider(s.Providers, "claude"); s.Providers[1].Hidden.Add("weekly:fable");
            s.Save(file);
            var back = BarSettings.Load(file);
            Assert.Equal(["codex", "claude"], back.Providers.Select(p => p.Id)); Assert.False(back.Providers[1].Enabled); Assert.Equal(["weekly:fable"], back.Providers[1].Hidden);
        }
        finally { File.Delete(file); }
    }

    [Fact] public void A_damaged_list_is_repaired()
    {
        var fixedUp = ProviderView.Normalize([null!, new() { Id = "" }, new() { Id = "gemini" }, new() { Id = "codex", Enabled = false, Hidden = null! },
                                              new() { Id = "codex" }, new() { Id = "claude", Enabled = false, Hidden = ["weekly", "weekly", " "] }]);
        Assert.Equal(["codex", "claude"], fixedUp.Select(p => p.Id));
        Assert.True(fixedUp[0].Enabled);                      // none was on: the first one is switched on again
        Assert.Empty(fixedUp[0].Hidden); Assert.Equal(["weekly"], fixedUp[1].Hidden);
        Assert.Equal(["claude", "codex"], ProviderView.Normalize(null).Select(p => p.Id));
    }

    [Fact] public void Order_and_switches_decide_the_rows()
    {
        var usage = new[] { Claude(S, Wk), Codex(Wk) };
        Assert.Equal(["codex", "claude"], ProviderView.Select(usage, Prefs(new ProviderPref { Id = "codex" }, new ProviderPref { Id = "claude" })).Select(r => r.Id));
        Assert.Equal(["codex"], ProviderView.Select(usage, Prefs(new ProviderPref { Id = "claude", Enabled = false })).Select(r => r.Id));
    }

    [Fact] public void A_provider_without_a_login_is_left_out_unless_nothing_else_is_there()
    {
        var none = ProviderUsage.Empty("codex", "Codex", ProviderStatus.NotInstalled);
        Assert.Equal(["claude"], ProviderView.Select([Claude(S), none], Prefs()).Select(r => r.Id));
        Assert.Equal(["claude", "codex"], ProviderView.Select([ProviderUsage.Empty("claude", "Claude", ProviderStatus.NotInstalled), none], Prefs()).Select(r => r.Id));
        Assert.Equal(["claude", "codex"], ProviderView.Select([], Prefs()).Select(r => r.Id));          // no data at all yet
    }

    [Fact] public void A_hidden_limit_stays_in_the_source_data_but_cannot_be_the_primary_ring()
    {
        var row = ProviderView.Select([Claude(S, Wk, Fa)], Prefs(new ProviderPref { Id = "claude", Hidden = ["weekly"] }))[0];
        Assert.Equal(["session", "weekly:fable"], row.Shown.Select(w => w.Id)); Assert.Equal(3, row.Windows.Count);
        Assert.Equal("weekly:fable", row.Primary!.Id);        // the ring, tray and forecast follow the shown limits, not the hidden tight one
    }

    [Fact] public void Hiding_everything_or_a_limit_that_is_gone_never_empties_the_ring()
    {
        var all = ProviderView.Select([Claude(S, Wk)], Prefs(new ProviderPref { Id = "claude", Hidden = ["session", "weekly"] }))[0];
        Assert.Equal(2, all.Shown.Count); Assert.Equal("weekly", all.Primary!.Id);
        var gone = ProviderView.Select([Claude(S)], Prefs(new ProviderPref { Id = "claude", Hidden = ["weekly:old-model"] }))[0];
        Assert.Equal("session", Assert.Single(gone.Shown).Id);
    }

    [Fact] public void With_more_than_three_limits_the_tightest_is_always_in_the_small_view()
    {
        var tight = W("weekly:z", "Zed", 97);
        var row = ProviderView.Select([Claude(S, Wk, Fa, W("weekly:b", "Bee", 5), tight)], Prefs())[0];
        Assert.Equal(["session", "weekly", "weekly:z"], row.Shown.Select(w => w.Id)); Assert.Same(tight, row.Primary);
    }

    [Fact] public void Spend_is_the_ring_only_when_nothing_else_is_shown()
    {
        var spend = W("spend", "Extra", 99);
        Assert.Equal("weekly", ProviderView.Select([Claude(Wk, spend)], Prefs())[0].Primary!.Id);
        Assert.Equal("spend", ProviderView.Select([Claude(Wk, spend)], Prefs(new ProviderPref { Id = "claude", Hidden = ["weekly"] }))[0].Primary!.Id);
    }

    [Fact] public void The_panel_refuses_to_empty_the_bar()
    {
        var prefs = Prefs();
        Assert.True(ProviderView.ToggleProvider(prefs, "claude")); Assert.False(ProviderView.ToggleProvider(prefs, "codex")); Assert.True(prefs[1].Enabled);
        Assert.True(ProviderView.ToggleProvider(prefs, "claude")); Assert.False(ProviderView.ToggleProvider(prefs, "nobody"));
        string[] have = ["session", "weekly"];
        Assert.True(ProviderView.ToggleLimit(prefs, "claude", "session", have)); Assert.False(ProviderView.ToggleLimit(prefs, "claude", "weekly", have));
        Assert.Equal(["session"], prefs[0].Hidden);
        Assert.True(ProviderView.ToggleLimit(prefs, "claude", "session", have)); Assert.Empty(prefs[0].Hidden);
        Assert.False(ProviderView.MoveTo(prefs, "claude", 0)); Assert.True(ProviderView.MoveTo(prefs, "codex", 0)); Assert.Equal(["codex", "claude"], prefs.Select(p => p.Id));
    }

    [Fact] public void Each_row_is_its_own_height_so_the_gap_between_providers_stays_the_same()
    {
        var rows = ProviderView.Select([Claude(S, Wk, Fa), Codex(Wk)], Prefs());
        Assert.Equal(ProviderView.SmallTotal(1) + ProviderView.RowAir, ProviderView.RowUnits(rows[1]), 1);   // one limit
        foreach (var r in rows) Assert.Equal(ProviderView.RowAir, ProviderView.RowUnits(r) - ProviderView.SmallTotal(r.Shown.Count), 1);
        Assert.InRange(ProviderView.RowAir, 20, 30);                                               // the gap between two providers: close to the rings-only gap (24)
        Assert.True(ProviderView.RowUnits(rows[0]) > ProviderView.RowUnits(rows[1]));
        var two = ProviderView.Select([Claude(S, Wk)], Prefs())[0];
        Assert.Equal(ProviderView.SmallTotal(2) + ProviderView.RowAir, ProviderView.RowUnits(two), 1);
        var many = ProviderView.Select([Claude(Enumerable.Range(0, 8).Select(i => W("k" + i, "L" + i, i)).ToArray())], Prefs())[0];
        Assert.InRange(ProviderView.RowUnits(many), 21.5f * 6, 172);                                // the open list of every limit still gets room
    }

    [Fact] public void The_settings_model_drives_the_same_rules_by_control_id()
    {
        var s = new BarSettings().Normalize(); var m = new SettingsModel(s, () => false, _ => { }, () => [Claude(S, Wk, Fa), Codex(Wk)]);
        var (controls, height) = PanelLayout.Build(m.Providers());
        Assert.DoesNotContain(controls, c => c.Id.StartsWith("prov:"));                         // both are on the bar: nothing to add, and no switch rows any more
        Assert.Equal(["limit:claude:session", "limit:claude:weekly", "limit:claude:weekly:fable", "limit:codex:weekly"], controls.Where(c => c.Kind == ControlKind.Chip && c.Id.StartsWith("limit:")).Select(c => c.Id));
        Assert.DoesNotContain(controls, c => c.Id.StartsWith("up:"));                           // the order is changed by dragging in the preview, not by a button
        Assert.True(height > PanelLayout.Build().Height);
        Assert.All(controls, c => Assert.True(c.Bounds.Right <= PanelLayout.Width - PanelLayout.Pad + 0.01f && c.Bounds.Bottom < height));

        Assert.True(m.Flag("limit:claude:weekly:fable")); m.Toggle("limit:claude:weekly:fable"); Assert.False(m.Flag("limit:claude:weekly:fable"));
        Assert.Equal(["weekly:fable"], s.Providers[0].Hidden);
        m.Toggle("limit:claude:session"); m.Toggle("limit:claude:weekly"); Assert.True(m.Flag("limit:claude:weekly"));      // the last one stays
        Assert.True(m.MoveTo("codex", 0)); Assert.False(m.MoveTo("codex", 0)); Assert.False(m.Press("refresh"));
        m.Toggle("prov:claude"); Assert.Contains(m.Providers(), p => p.Id == "claude" && !p.Enabled);
        m.Toggle("prov:codex"); Assert.Contains(m.Providers(), p => p.Id == "codex" && p.Enabled);
        Assert.Equal(["limit:codex:weekly"], PanelLayout.Build(m.Providers()).Controls.Where(c => c.Kind == ControlKind.Chip && c.Id.StartsWith("limit:")).Select(c => c.Id));   // claude is off
        // a provider that is off waits as "+ Claude" inside the preview, in a corner the bar does not use on that edge
        foreach (var side in Enum.GetValues<Side>())
        {
            var off = PanelLayout.Build(m.Providers(), null, side).Controls; var box = off.First(c => c.Id == "preview").Bounds;
            var add = Assert.Single(off, c => c.Kind == ControlKind.Add); Assert.Equal("prov:claude", add.Id);
            Assert.True(add.Bounds.X >= box.X && add.Bounds.Right <= box.Right && add.Bounds.Y >= box.Y && add.Bounds.Bottom <= box.Bottom);
            Assert.Equal(side == Side.Left, add.Bounds.X > box.X + box.W / 2); Assert.Equal(side == Side.Bottom, add.Bounds.Y < box.Y + box.H / 2);
            Assert.Equal("prov:claude", PanelLayout.HitControl(off, add.Bounds.X + 5, add.Bounds.Y + 5)?.Id);        // it lies on top of the preview
        }
        m.Toggle("prov:claude"); Assert.Contains(m.Providers(), p => p.Id == "claude" && p.Enabled);
    }

    [Fact] public void The_x_on_a_gauge_removes_its_provider_and_sits_away_from_the_text()
    {
        SmallHit a = new("claude", 100, 60, 22, new Area(70, 90, 60, 36)), b = new("codex", 100, 200, 22, new Area(75, 230, 50, 18));
        foreach (var place in Enum.GetValues<TextPlace>())
        {
            var (x, y) = ProviderView.BadgeAt(a, place);
            Assert.Equal(("remove", "claude"), ProviderView.HitAt([a, b], x, y, badges: place));
            Assert.Equal(place != TextPlace.Right, x > a.Cx); Assert.Equal(place == TextPlace.Above, y > a.Cy);       // the corner the text is not at
            Assert.NotEqual("remove", ProviderView.HitAt([a], x, y, badges: place)?.Kind);                          // the last provider cannot be removed: no x
            Assert.NotEqual("remove", ProviderView.HitAt([a, b], x, y)?.Kind);                                      // and none unless asked for
        }
        Assert.Equal(("ring", "claude"), ProviderView.HitAt([a, b], 90, 70, badges: TextPlace.Below));
    }

    [Fact] public void Each_limit_has_its_own_colour_and_it_is_picked_from_a_row_of_choices()
    {
        var s = new BarSettings().Normalize(); var m = new SettingsModel(s, () => false, _ => { }, () => [Claude(S, Wk, Fa), Codex(Wk)]);
        var rows = ProviderView.Select([Claude(S, Wk, Fa), Codex(Wk)], s.Providers);
        Assert.Equal(3, rows[0].Tints!.Values.Distinct().Count());                              // three limits, three colours
        Assert.Equal(0xE86A3F, rows[0].Tints!["session"]); Assert.Equal(0x3DDC97, rows[1].Tints!["weekly"]);   // the first is the brand colour
        var hidden = ProviderView.Select([Claude(S, Wk, Fa)], Prefs(new ProviderPref { Id = "claude", Hidden = ["session"] }));
        Assert.Equal(rows[0].Tints!["weekly:fable"], hidden[0].Tints!["weekly:fable"]);         // hiding one does not recolour the others

        var controls = PanelLayout.Build(m.Providers()).Controls;
        var dot = controls.First(c => c.Id == "color:claude:weekly"); var chip = controls.First(c => c.Id == "limit:claude:weekly");
        Assert.Equal("color:claude:weekly", PanelLayout.HitControl(controls, dot.Bounds.X + 8, dot.Bounds.Y + 8)?.Id);         // the dot wins on its own spot
        Assert.Equal("limit:claude:weekly", PanelLayout.HitControl(controls, chip.Bounds.Right - 8, chip.Bounds.Y + 8)?.Id);   // the rest is the chip
        Assert.DoesNotContain(controls, c => c.Kind == ControlKind.Pick);                       // the choices are closed until a dot is clicked
        Assert.False(m.Press("color:claude:weekly"));                                           // the dot itself changes nothing
        var open = PanelLayout.Build(m.Providers(), "color:claude:weekly:fable");               // a key with a colon in it
        var picks = open.Controls.Where(c => c.Kind == ControlKind.Pick).ToList();
        Assert.Equal(ProviderView.Palette.Length, picks.Count); Assert.True(open.Height > PanelLayout.Build(m.Providers()).Height);
        Assert.All(picks, c => Assert.True(c.Bounds.X >= PanelLayout.Pad - 0.01f && c.Bounds.Right <= PanelLayout.Width - PanelLayout.Pad + 0.01f));
        Assert.Equal(picks[5].Id, PanelLayout.HitControl(open.Controls, picks[5].Bounds.X + 10, picks[5].Bounds.Y + 10)?.Id);
        Assert.Single(picks, c => m.IsPicked(c.Id));                                            // its current colour is marked
        Assert.Equal(ProviderView.Palette, picks.Select(c => m.PickTint(c.Id)));
        Assert.True(m.Press(picks[5].Id)); Assert.True(m.IsPicked(picks[5].Id));
        Assert.Equal(ProviderView.Palette[5], m.Tint("color:claude:weekly:fable"));
        Assert.Equal(ProviderView.Palette[5], ProviderView.Select([Claude(S, Wk, Fa)], s.Providers)[0].Tints!["weekly:fable"]);
        Assert.Equal(["weekly:fable"], s.Providers[0].Colors.Keys);                             // only that limit changed
        Assert.False(m.Press("pick:claude:99:weekly")); Assert.False(m.Press("pick:nobody:1:weekly")); Assert.False(m.Press("pick:claude:x:weekly"));
        Assert.True(m.Flag("limit:claude:weekly"));                                             // choosing a colour hides nothing
        Assert.DoesNotContain(PanelLayout.Build(m.Providers(), "color:codex:nothing").Controls, c => c.Kind == ControlKind.Pick);   // a dot that is gone opens nothing
    }

    [Fact] public void Colours_and_the_names_switch_survive_a_save_and_bad_colours_are_dropped()
    {
        var file = Path.Combine(Path.GetTempPath(), "ub-set-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new BarSettings().Normalize(); Assert.True(s.LimitNames);
            var sm = new SettingsModel(s, () => false, _ => { }); Assert.Equal(0, sm.Index("under"));
            sm.SetIndex("under", 2); Assert.False(s.ShowNumbers); Assert.Equal(2, sm.Index("under"));
            Assert.InRange(ClosedRowUnits(ProviderView.Select([Claude(S, Wk)], s.Providers), s.ShowNumbers), 70, 85);   // rings only: just the rings
            sm.SetIndex("under", 1); Assert.True(s.ShowNumbers); Assert.False(s.LimitNames); Assert.Equal(1, sm.Index("under"));
            s.Providers[0].Colors["weekly"] = "#4DA3FF"; s.Providers[0].Colors["session"] = "blue"; s.Save(file);
            var back = BarSettings.Load(file);
            Assert.False(back.LimitNames); Assert.Equal("#4DA3FF", Assert.Single(back.Providers[0].Colors).Value);
            Assert.Equal(0x4DA3FF, ProviderView.TintOf(back.Providers[0], "claude", "weekly", 1));
            Assert.Equal(ProviderView.DefaultTint("claude", 0), ProviderView.TintOf(back.Providers[0], "claude", "session", 0));
        }
        finally { File.Delete(file); }
    }

    [Fact] public void A_limit_switched_on_becomes_the_outer_ring_and_removing_one_moves_the_outer_ones_in()
    {
        var prefs = Prefs(); string[] have = ["session", "weekly", "weekly:fable"]; var usage = new[] { Claude(S, Wk, Fa) };
        string[] Rings() => ProviderView.Select(usage, prefs)[0].Shown.Select(w => w.Id).ToArray();     // inner ring first
        Assert.Equal(have, Rings());                                                                    // untouched: the provider's own order
        Assert.True(ProviderView.ToggleLimit(prefs, "claude", "session", have));
        Assert.Equal(["weekly", "weekly:fable"], Rings());                                              // the inner one removed: the others move in
        Assert.True(ProviderView.ToggleLimit(prefs, "claude", "session", have));
        Assert.Equal(["weekly", "weekly:fable", "session"], Rings());                                   // switched on again: now the outer ring
        Assert.True(ProviderView.ToggleLimit(prefs, "claude", "weekly:fable", have));
        Assert.Equal(["weekly", "session"], Rings());                                                   // the middle one removed
        Assert.True(ProviderView.ToggleLimit(prefs, "claude", "weekly", have)); Assert.False(ProviderView.ToggleLimit(prefs, "claude", "session", have));   // the last one stays
        Assert.True(ProviderView.ToggleLimit(prefs, "claude", "weekly:fable", have)); Assert.True(ProviderView.ToggleLimit(prefs, "claude", "weekly", have));
        Assert.Equal(["session", "weekly:fable", "weekly"], Rings());
        var later = ProviderView.Select([Claude(S, Wk, Fa, W("weekly:new", "New", 99))], prefs)[0];
        Assert.Equal("weekly:new", later.Shown[^1].Id); Assert.Equal(3, later.Shown.Count);   // a newly detected tight limit joins as the outer ring (three at most)
        Assert.Equal(20, ProviderView.RingR(1)); Assert.True(ProviderView.RingR(3) > ProviderView.RingR(2) && ProviderView.RingR(2) > ProviderView.RingR(1));   // rings are added outside
    }

    [Fact] public void Ring_order_survives_a_save()
    {
        var file = Path.Combine(Path.GetTempPath(), "ub-set-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new BarSettings().Normalize(); string[] have = ["session", "weekly"];
            ProviderView.ToggleLimit(s.Providers, "claude", "session", have); ProviderView.ToggleLimit(s.Providers, "claude", "session", have); s.Save(file);
            Assert.Equal(["weekly", "session"], BarSettings.Load(file).Providers[0].Order);
        }
        finally { File.Delete(file); }
    }

    [Fact] public void Numbers_without_names_take_only_the_room_they_need()
    {
        var usual = ProviderView.Select([Claude(S, Wk, Fa)], Prefs());                              // 90%, 40%, 70% left
        var full = ProviderView.Select([Codex(W("weekly", "Week", 0))], Prefs());                   // 100% left, 0% used
        var room = ProviderView.NumberRoom(usual);
        Assert.InRange(room, 34.3f, 40f);                                                           // "65%" is 34.3 wide in Segoe UI Bold 17; it was a fixed 56
        Assert.Equal(room, ProviderView.NumberRoom(ProviderView.Select([Codex(W("weekly", "Week", 95))], Prefs())));   // "5%": still two digits of room, so the bar keeps its size
        Assert.InRange(ProviderView.NumberRoom(full), 44.1f, 50f);                                  // "100%" needs more
        Assert.Equal(room, ProviderView.NumberRoom(full, remaining: false));                        // the same limit shown as used: "0%"
        Assert.True(ProviderView.NumberRoom(ProviderView.Select([Codex(W("weekly", "Week", 95))], Prefs()), safe: true) > room);   // the "!" of a low limit
        Assert.True(ProviderView.NumberRoom([new("codex", "Codex", [new("Week", 40, null, true, "weekly")], ProviderStatus.Ok, DateTimeOffset.UnixEpoch) { }]) >= room);
        foreach (var place in Enum.GetValues<TextPlace>())
        {
            // the body follows: narrower than with the old fixed room, and with the same padding round the block as before
            Assert.True(ProviderView.CellUnits(usual, false, true, place, room) <= ProviderView.CellUnits(usual, false, true, place));
            Assert.Equal(ProviderView.CellUnits(usual, false, true, place) - ProviderView.SmallBlock(3, false, true, place).W,
                         ProviderView.CellUnits(usual, false, true, place, room) - ProviderView.SmallBlock(3, false, true, place, room).W, 3);
            Assert.Equal(ProviderView.CellUnits(usual, true, true, place), ProviderView.CellUnits(usual, true, true, place, room));       // with names: unchanged
        }
        Assert.True(ProviderView.CellUnits(usual, false, true, TextPlace.Left, room) < ProviderView.CellUnits(usual, false, true, TextPlace.Left) - 15);
    }

    [Fact] public void The_body_is_only_as_big_as_what_is_on_it()
    {
        var one = ProviderView.Select([Codex(Wk)], Prefs()); var three = ProviderView.Select([Claude(S, Wk, Fa)], Prefs());
        Assert.Equal(100f, ProviderView.CellUnits(three, true, true));   // names and numbers: the 78-unit text lines and 11 units of padding each side
        Assert.True(ProviderView.CellUnits(one, false, true) < 88);                                // numbers only: narrower
        Assert.True(ProviderView.CellUnits(one, false, false) < ProviderView.CellUnits(one, false, true));   // rings only: narrower still
        Assert.True(ProviderView.CellUnits(three, false, false) > ProviderView.CellUnits(one, false, false)); // more rings need more room
        Assert.InRange(ProviderView.CellUnits(three, false, false), 2 * ProviderView.RingR(3) + ProviderView.RingStroke + 10, 88);
        Assert.Equal(RowUnits(three, true), ClosedRowUnits(three, true));           // with text: one height, closed and open
        Assert.True(ClosedRowUnits(one, false) < 100 && ClosedRowUnits(one, false) >= 2 * ProviderView.RingR(1) + 20);
        Assert.True(RowUnits(three, false) >= 21.5f * 5 + 8);                         // the open view still has room for every limit
        Assert.True(RowUnits(three, false) >= ClosedRowUnits(three, false));
    }

    [Fact] public void A_closed_strip_is_as_snug_around_the_gauges_as_a_side_bar()
    {
        var one = ProviderView.Select([Codex(Wk)], Prefs()); var three = ProviderView.Select([Claude(S, Wk, Fa)], Prefs());
        // side bar, rings only: (cell - ring) / 2 on each side. The strip must leave the same around its gauges.
        var sideMargin = (ProviderView.CellUnits(one, false, false) - (2 * ProviderView.RingR(1) + ProviderView.RingStroke)) / 2;
        var stripMargin = (ProviderView.StripUnits(one, false).Closed - (2 * ProviderView.RingR(1) + ProviderView.RingStroke)) / 2;
        Assert.Equal(sideMargin, stripMargin, 1);
        Assert.Equal(ProviderView.SmallTotal(3) + 26, ProviderView.StripUnits(three, true).Closed, 1);     // with text: the gauge, its lines, and that margin
        Assert.True(ProviderView.StripUnits(one, true).Closed < 108);                                      // it was a fixed 108 before
        foreach (var rows in new[] { one, three }) foreach (var text in new[] { true, false })
        {
            var (closed, open) = ProviderView.StripUnits(rows, text);
            Assert.True(open >= closed); Assert.True(open >= 21.5f * (2 + rows[0].Windows.Count) + 8);     // open: room for every limit's line
        }
    }

    [Fact] public void Numbers_beside_the_gauges_make_a_shallower_longer_strip()
    {
        var two = ProviderView.Select([Claude(S, Wk), Codex(Wk)], Prefs()); var three = ProviderView.Select([Claude(S, Wk, Fa)], Prefs());
        foreach (var rows in new[] { two, three })
        {
            Assert.True(ProviderView.StripUnits(rows, true, TextPlace.Right).Closed < ProviderView.StripUnits(rows, true, TextPlace.Below).Closed);      // shallower
            Assert.True(ProviderView.CellUnits(rows, true, true, TextPlace.Right) > ProviderView.CellUnits(rows, true, true));                       // and longer
            Assert.True(ProviderView.CellUnits(rows, false, true, TextPlace.Right) < ProviderView.CellUnits(rows, true, true, TextPlace.Right));    // without names: less long
            Assert.True(ProviderView.StripUnits(rows, true, TextPlace.Right).Closed >= 2 * ProviderView.RingR(rows[0].Shown.Count) + ProviderView.RingStroke + 20 - 0.01f);
        }
        Assert.Equal(ProviderView.StripUnits(two, false, TextPlace.Right), ProviderView.StripUnits(two, false, TextPlace.Below));                        // rings only: nothing to put beside
    }

    [Fact] public void The_text_can_sit_on_any_side_of_its_gauge()
    {
        var rows = ProviderView.Select([Claude(S, Wk, Fa)], Prefs()); const int n = 3;
        var d = ProviderView.RingD(n);
        foreach (var place in Enum.GetValues<TextPlace>())
        {
            var (w, h) = ProviderView.SmallBlock(n, true, true, place); var (dx, dy) = ProviderView.RingOffset(n, true, true, place);
            Assert.True(w >= d && h >= d - 0.01f);                                                  // the gauge always fits in the block
            Assert.InRange(Math.Abs(dx) + d / 2, 0, w / 2 + 0.01f); Assert.InRange(Math.Abs(dy) + ProviderView.RingR(n), 0, h / 2 + 0.01f);   // and stays inside it
            Assert.True(ProviderView.CellUnits(rows, true, true, place) >= w + 20);               // padding round it on a side bar or strip
            Assert.True(ProviderView.StripUnits(rows, true, place).Closed >= h + 20);
            Assert.True(ProviderView.ClosedRowUnits(rows[0], true, place) >= h + 24);
            Assert.Equal((d, d), ProviderView.SmallBlock(n, true, false, place)); Assert.Equal((0f, 0f), ProviderView.RingOffset(n, true, false, place));   // rings only: no text, no offset
        }
        Assert.True(ProviderView.RingOffset(n, true, true, TextPlace.Below).Dy < 0 && ProviderView.RingOffset(n, true, true, TextPlace.Above).Dy > 0);   // the gauge is on the far side of the text
        Assert.True(ProviderView.RingOffset(n, true, true, TextPlace.Right).Dx < 0 && ProviderView.RingOffset(n, true, true, TextPlace.Left).Dx > 0);
        Assert.Equal(ProviderView.SmallBlock(n, true, true, TextPlace.Left), ProviderView.SmallBlock(n, true, true, TextPlace.Right));
        Assert.Equal(ProviderView.SmallBlock(n, true, true, TextPlace.Above), ProviderView.SmallBlock(n, true, true, TextPlace.Below));
    }

    [Fact] public void Dragging_the_text_picks_the_side_the_pointer_is_on()
    {
        Assert.Equal(TextPlace.Below, ProviderView.PlaceFor(3, 40)); Assert.Equal(TextPlace.Above, ProviderView.PlaceFor(-10, -40));
        Assert.Equal(TextPlace.Right, ProviderView.PlaceFor(40, 12)); Assert.Equal(TextPlace.Left, ProviderView.PlaceFor(-40, -12));
        var s = new BarSettings().Normalize(); var m = new SettingsModel(s, () => false, _ => { });
        Assert.Equal(TextPlace.Below, m.Place); m.Place = TextPlace.Left; Assert.Equal(TextPlace.Left, s.TextPlace);
    }

    [Fact] public void The_text_place_is_saved_and_the_old_beside_switch_becomes_right()
    {
        var file = Path.Combine(Path.GetTempPath(), "ub-set-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(file, """{"NumbersBeside":true,"Side":1}""");                               // on the top edge, where the old switch worked
            var old = BarSettings.Load(file); Assert.Equal(TextPlace.Right, old.TextPlace); Assert.False(old.NumbersBeside);
            File.WriteAllText(file, """{"NumbersBeside":true,"Side":2}""");                               // on a side, where it did nothing: the look stays
            Assert.Equal(TextPlace.Below, BarSettings.Load(file).TextPlace);
            old.TextPlace = TextPlace.Above; old.Save(file); Assert.Equal(TextPlace.Above, BarSettings.Load(file).TextPlace);
            File.WriteAllText(file, """{"TextPlace":17}"""); Assert.Equal(TextPlace.Below, BarSettings.Load(file).TextPlace);       // a value that does not exist
            File.WriteAllText(file, """{"SizePercent":85}"""); Assert.Equal(TextPlace.Below, BarSettings.Load(file).TextPlace);     // a file from before
        }
        finally { File.Delete(file); }
    }

    [Fact] public void The_preview_knows_what_the_pointer_is_on_and_where_a_dragged_gauge_goes()
    {
        // a side bar: claude above codex, text under each gauge
        SmallHit a = new("claude", 100, 60, 22, new Area(70, 90, 60, 36)), b = new("codex", 100, 200, 22, new Area(75, 230, 50, 18));
        SmallHit[] hits = [a, b];
        Assert.Equal(("text", "claude"), ProviderView.HitAt(hits, 100, 100)); Assert.Equal(("ring", "claude"), ProviderView.HitAt(hits, 110, 55));
        Assert.Equal(("ring", "codex"), ProviderView.HitAt(hits, 100, 222)); Assert.Equal(("text", "codex"), ProviderView.HitAt(hits, 100, 227));   // where they nearly touch, the text wins
        Assert.Null(ProviderView.HitAt(hits, 20, 150)); Assert.Null(ProviderView.HitAt([new("codex", 50, 50, 22, default)], 50, 90));               // rings only: no text to grab
        Assert.Equal(0, ProviderView.OrderIndexAt(hits, 300, 100)); Assert.Equal(1, ProviderView.OrderIndexAt(hits, -40, 160));                     // above or below the middle between them
        // a strip: side by side, and listed right to left
        SmallHit[] strip = [new("codex", 300, 50, 22, default), new("claude", 100, 50, 22, default)];
        Assert.Equal(0, ProviderView.OrderIndexAt(strip, 260, 400)); Assert.Equal(1, ProviderView.OrderIndexAt(strip, 120, -90));
        Assert.Equal(-1, ProviderView.OrderIndexAt([a], 0, 0));
    }

    [Fact] public void A_click_on_a_gauge_finds_the_ring_under_it()
    {
        // a gauge of three rings drawn at half size: its outer edge is at (RingR(3) + stroke / 2) / 2
        var hit = new SmallHit("claude", 100, 100, (ProviderView.RingR(3) + ProviderView.RingStroke / 2) / 2, default);
        float At(int ring) => 100 + (ProviderView.RingBase + ring * ProviderView.RingPitch) / 2;
        for (var ring = 0; ring < 3; ring++) Assert.Equal(ring, ProviderView.RingIndexAt(hit, At(ring), 100, 3));
        Assert.Equal(0, ProviderView.RingIndexAt(hit, 100, 100, 3)); Assert.Equal(2, ProviderView.RingIndexAt(hit, 100, 100 + 40, 3));   // the icon counts as the inner ring; outside as the outer
        Assert.Equal(0, ProviderView.RingIndexAt(new SmallHit("codex", 0, 0, 22, default), 20, 0, 1));
        var s = new BarSettings().Normalize(); var m = new SettingsModel(s, () => false, _ => { }, () => [Claude(S, Wk, Fa)]);
        Assert.Equal(m.RingKeys("claude").Count, ProviderView.Select([Claude(S, Wk, Fa)], s.Providers)[0].Shown.Count); Assert.Empty(m.RingKeys("nobody"));
        Assert.Equal(ControlKind.Tiles, PanelLayout.Build().Controls.First(c => c.Id == "colors").Kind);
    }

    [Fact] public void A_dragged_provider_takes_its_new_place_among_the_ones_shown()
    {
        var prefs = Prefs();
        Assert.False(ProviderView.MoveTo(prefs, "claude", 0)); Assert.True(ProviderView.MoveTo(prefs, "claude", 1)); Assert.Equal(["codex", "claude"], prefs.Select(p => p.Id));
        Assert.True(ProviderView.MoveTo(prefs, "claude", -5)); Assert.Equal(["claude", "codex"], prefs.Select(p => p.Id));
        Assert.True(ProviderView.MoveTo(prefs, "claude", 9)); Assert.False(ProviderView.MoveTo(prefs, "nobody", 0));
        ProviderView.ToggleProvider(prefs, "codex"); Assert.False(ProviderView.MoveTo(prefs, "claude", 1));                    // only one is shown: nowhere to go
        var s = new BarSettings().Normalize(); var m = new SettingsModel(s, () => false, _ => { });
        Assert.True(m.MoveTo("codex", 0)); Assert.Equal(["codex", "claude"], s.Providers.Select(p => p.Id));
        m.SetIndex("colors", 1); Assert.True(s.ColorBlindSafe && !s.MonoColors); Assert.Equal(1, m.Index("colors"));
        m.SetIndex("colors", 2); Assert.True(s.MonoColors && !s.ColorBlindSafe); m.SetIndex("colors", 0); Assert.False(s.MonoColors || s.ColorBlindSafe);
    }

    [Fact] public void Colour_blind_safe_colours_keep_their_place_and_follow_the_switch()
    {
        Assert.Equal(ProviderView.Palette.Length, ProviderView.SafePalette.Length);
        Assert.Equal(ProviderView.SafePalette.Length, ProviderView.SafePalette.Distinct().Count());
        for (var i = 0; i < ProviderView.Palette.Length; i++) Assert.Equal(ProviderView.SafePalette[i], ProviderView.SafeOf(ProviderView.Palette[i]));
        Assert.Equal(0x123456, ProviderView.SafeOf(0x123456));
        var s = new BarSettings().Normalize(); var m = new SettingsModel(s, () => false, _ => { }, () => [Claude(S, Wk, Fa)]);
        var plain = m.Tint("color:claude:weekly"); m.SetIndex("colors", 1); Assert.True(s.ColorBlindSafe);
        Assert.Equal(ProviderView.SafeOf(plain), m.Tint("color:claude:weekly"));
        var safePicks = PanelLayout.Build(m.Providers(), "color:claude:weekly").Controls.Where(c => c.Kind == ControlKind.Pick).ToList();
        Assert.Equal(ProviderView.SafePalette, safePicks.Select(c => m.PickTint(c.Id)));        // in safe mode only safe colours are offered
        m.Press(safePicks[6].Id); Assert.Equal(ProviderView.SafePalette[6], m.Tint("color:claude:weekly"));
        m.SetIndex("colors", 0); Assert.Equal(ProviderView.Palette[6], m.Tint("color:claude:weekly")); // and the choice is the same place in the standard set
    }

    [Fact]
    public void The_bar_in_the_preview_can_be_resized_by_its_handle_and_dragged_to_an_edge()
    {
        // size: the preview bar grows with the setting, and the reverse gives the setting back, inside 60 to 120
        Assert.Equal(1f, ProviderView.PreviewGrow(120), 3); Assert.Equal(0.6f, ProviderView.PreviewGrow(60), 3);
        foreach (var size in new[] { 60, 73, 85, 100, 120 }) Assert.Equal(size, ProviderView.SizeForGrow(ProviderView.PreviewGrow(size)));
        Assert.Equal(60, ProviderView.SizeForGrow(0.1f)); Assert.Equal(120, ProviderView.SizeForGrow(3f));
        // the handle: held still it changes nothing; pulled away from the edge the bar grows, pushed towards it the bar shrinks
        Assert.Equal(85, ProviderView.SizeForDrag(85, 70f, 70f));
        Assert.True(ProviderView.SizeForDrag(85, 70f, 76f) > 85); Assert.True(ProviderView.SizeForDrag(85, 70f, 64f) < 85);
        Assert.Equal(120, ProviderView.SizeForDrag(85, 70f, 400f)); Assert.Equal(60, ProviderView.SizeForDrag(85, 70f, 1f)); Assert.Equal(85, ProviderView.SizeForDrag(85, 0f, 50f));
        var box = new Area(18, 52, 336, 232); var bar = new Area(284, 80, 70, 176);     // a bar on the right edge of the box
        Assert.Equal(70f, ProviderView.DepthAt(box, Side.Right, 284, 100), 3); Assert.Equal(48f, ProviderView.DepthAt(box, Side.Top, 100, 100), 3);
        Assert.Equal((284f, 168f), ProviderView.HandleAt(bar, Side.Right)); Assert.Equal((354f, 168f), ProviderView.HandleAt(bar, Side.Left));
        // what the pointer is on: the handle before the bar, a gauge before the bar, the bar's body, nothing outside it
        var hits = new List<SmallHit> { new("claude", 320, 120, 20, new Area(300, 146, 40, 30)) };
        Assert.Equal(("size", ""), ProviderView.HitAt(hits, bar, Side.Right, 286, 170)); Assert.Equal(("ring", "claude"), ProviderView.HitAt(hits, bar, Side.Right, 320, 120));
        Assert.Equal(("text", "claude"), ProviderView.HitAt(hits, bar, Side.Right, 320, 160)); Assert.Equal(("bar", ""), ProviderView.HitAt(hits, bar, Side.Right, 320, 230));
        Assert.Null(ProviderView.HitAt(hits, bar, Side.Right, 100, 100)); Assert.Null(ProviderView.HitAt(hits, default, Side.Right, 320, 230));
        // dragged: the edge the pointer is nearest to, and none while it crosses the middle
        Assert.Null(ProviderView.SideAt(box, 126, 166)); Assert.Null(ProviderView.SideAt(box, 186, 168));
        Assert.Equal(Side.Left, ProviderView.SideAt(box, 30, 170)); Assert.Equal(Side.Right, ProviderView.SideAt(box, 340, 170));
        Assert.Equal(Side.Top, ProviderView.SideAt(box, 180, 60)); Assert.Equal(Side.Bottom, ProviderView.SideAt(box, 180, 275));
    }

    [Fact]
    public void The_open_view_lists_the_limits_in_ring_order_and_the_rest_after()
    {
        var u = new ProviderUsage("claude", "Claude", [new UsageWindow("5h", 10, null), new UsageWindow("Week", 20, null), new UsageWindow("Fable", 30, null, false, "weekly:fable")], ProviderStatus.Ok, null);
        Assert.Equal(["5h", "Week", "Fable"], u.Listed.Select(w => w.Label));                                           // nothing chosen: the provider's own order
        var row = u with { SmallKeys = ["weekly", "session"] };                                                                  // Week is the inner ring, 5h outside it, Fable found no ring
        Assert.Equal(["Week", "5h"], row.Shown.Select(w => w.Label)); Assert.Equal(["Week", "5h", "Fable"], row.Listed.Select(w => w.Label));
        // Fable switched off: gone from the open view too, and the open view is a line shorter
        var off = row with { HiddenKeys = ["weekly:fable"] };
        Assert.Equal(["Week", "5h"], off.Listed.Select(w => w.Label));
        var selected = ProviderView.Select([u], [new ProviderPref { Id = "claude", Hidden = ["weekly:fable"] }])[0];
        Assert.Equal(["5h", "Week"], selected.Listed.Select(w => w.Label));
        Assert.True(ProviderView.RowUnits(selected) <= ProviderView.RowUnits(ProviderView.Select([u], [new ProviderPref { Id = "claude" }])[0]));
    }
}
