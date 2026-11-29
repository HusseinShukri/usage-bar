using Xunit;

namespace UsageBar.Core.Tests;

public class LimitDetectionTests
{
    // The shape of a live Claude response on 2026-11-13 (numbers and names only): three limits, spend switched off.
    const string ClaudeLimits = """
    {"five_hour":{"utilization":18.0,"resets_at":"2026-11-13T16:00:00.372173+00:00"},
     "seven_day":{"utilization":67.0,"resets_at":"2026-11-14T03:00:00.372197+00:00"},
     "seven_day_opus":null,"seven_day_sonnet":null,
     "extra_usage":{"is_enabled":false,"utilization":null},
     "limits":[
       {"kind":"session","group":"session","percent":18,"severity":"normal","resets_at":"2026-11-13T16:00:00.372173+00:00","scope":null,"is_active":false},
       {"kind":"weekly_all","group":"weekly","percent":67,"severity":"normal","resets_at":"2026-11-14T03:00:00.372197+00:00","scope":null,"is_active":true},
       {"kind":"weekly_scoped","group":"weekly","percent":27,"severity":"normal","resets_at":"2026-11-14T03:00:00.372409+00:00","scope":{"model":{"id":null,"display_name":"Fable"},"surface":null},"is_active":false}],
     "spend":{"used":{"amount_minor":0,"currency":"USD","exponent":2},"limit":null,"percent":0,"enabled":false}}
    """;

    [Fact] public void Claude_finds_every_limit_in_the_list_with_stable_keys()
    {
        var w = UsageParsers.ParseClaude(ClaudeLimits);
        Assert.Equal(["5h", "Week", "Fable"], w.Select(x => x.Label));
        Assert.Equal(["session", "weekly", "weekly:fable"], w.Select(x => x.Id));
        Assert.Equal([82.0, 33.0, 73.0], w.Select(x => x.Remaining));          // `percent` is the USED share, like `utilization`
        Assert.All(w, x => Assert.NotNull(x.ResetsAt));
    }

    [Fact] public void Claude_old_shape_still_gives_the_same_two_limits_and_keys()
    {
        var w = UsageParsers.ParseClaude("""{"five_hour":{"utilization":10,"resets_at":"2026-11-12T11:29:59+00:00"},"seven_day":{"utilization":48},"extra_usage":{"is_enabled":false}}""");
        Assert.Equal(["session", "weekly"], w.Select(x => x.Id)); Assert.Equal(["5h", "Week"], w.Select(x => x.Label));
    }

    [Fact] public void Claude_old_shape_picks_up_other_limit_objects_by_name()
    {
        var w = UsageParsers.ParseClaude("""{"seven_day":{"utilization":40},"seven_day_opus":{"utilization":75,"resets_at":"2026-11-14T03:00:00+00:00"},"five_hour":{"utilization":5},"seven_day_sonnet":null}""");
        Assert.Equal(["5h", "Week", "Opus"], w.Select(x => x.Label)); Assert.Equal("weekly:opus", w[2].Id); Assert.Equal(25, w[2].Remaining);
    }

    [Fact] public void Claude_the_old_keys_fill_in_what_the_list_did_not_give()
    {
        // the list lost its 5-hour entry and gained a model limit: the 5-hour limit still comes from the old key, nothing is doubled
        var w = UsageParsers.ParseClaude("""{"five_hour":{"utilization":18},"seven_day":{"utilization":99},"seven_day_opus":{"utilization":50},"limits":[{"kind":"weekly_all","group":"weekly","percent":67},{"kind":"weekly_scoped","group":"weekly","percent":27,"scope":{"model":{"display_name":"Opus"}}}]}""");
        Assert.Equal(["session", "weekly", "weekly:opus"], w.Select(x => x.Id));
        Assert.Equal([18.0, 67.0, 27.0], w.Select(x => x.Used));           // where both shapes name a limit, the list wins
    }

    [Fact] public void Claude_a_limit_keeps_its_key_whichever_shape_names_it()
    {
        var list = UsageParsers.ParseClaude("""{"limits":[{"kind":"weekly_scoped","group":"weekly","percent":27,"scope":{"model":{"display_name":"Opus"}}}]}""");
        var old = UsageParsers.ParseClaude("""{"seven_day_opus":{"utilization":27}}""");
        Assert.Equal(list[0].Id, old[0].Id); Assert.Equal(list[0].Label, old[0].Label);
    }

    [Fact] public void Claude_a_limit_marked_not_active_is_still_shown()      // live, the real 5-hour limit has is_active false
    {
        Assert.Equal("session", Assert.Single(UsageParsers.ParseClaude("""{"limits":[{"kind":"session","group":"session","percent":18,"is_active":false}]}""")).Id);
    }

    [Fact] public void Codex_two_windows_of_unknown_length_stay_two_limits()
    {
        var w = UsageParsers.ParseCodex("""{"rate_limit":{"primary_window":{"used_percent":5},"secondary_window":{"used_percent":40}}}""");
        Assert.Equal(2, w.Count); Assert.Equal(2, w.Select(x => x.Id).Distinct().Count());
    }

    [Fact] public void Claude_an_empty_or_useless_list_falls_back_to_the_old_keys()
    {
        foreach (var limits in new[] { "[]", "null", "\"soon\"", "[{\"kind\":\"session\",\"group\":\"session\",\"percent\":\"18\"}]", "[1,null,\"x\",[]]" })
        {
            var w = UsageParsers.ParseClaude("{\"limits\":" + limits + ",\"five_hour\":{\"utilization\":18},\"seven_day\":{\"utilization\":67}}");
            Assert.Equal(["session", "weekly"], w.Select(x => x.Id));
        }
    }

    [Fact] public void Claude_duplicates_out_of_range_numbers_and_unknown_kinds_are_handled()
    {
        var w = UsageParsers.ParseClaude("""
        {"limits":[
          {"kind":"session","group":"session","percent":140},
          {"kind":"session","group":"session","percent":3},
          {"kind":"weekly_all","group":"weekly","percent":-5},
          {"kind":"monthly_team_pool","group":"monthly","percent":12.5},
          {"kind":"weekly_scoped","group":"weekly","percent":50,"scope":{"model":null,"surface":"Cowork"}},
          {"group":"weekly","percent":9,"scope":{"model":{"display_name":"Claude Sonnet 4.5"}}}]}
        """);
        Assert.Equal(["session", "weekly", "weekly:claude sonnet 4.5", "weekly:cowork", "monthly_team_pool"], w.Select(x => x.Id));
        Assert.Equal(100, w[0].Used);                                        // clamped; the second "session" is dropped, the first one wins
        Assert.Equal(0, w[1].Used);
        Assert.Equal("Claude", w[2].Label); Assert.Equal("Cowork", w[3].Label); Assert.Equal("Monthly", w[4].Label);
        Assert.All(w, x => Assert.True(x.Label.Length <= 7));
    }

    [Fact] public void Claude_never_lists_more_than_eight_limits()
    {
        var many = string.Join(",", Enumerable.Range(0, 40).Select(i => $"{{\"kind\":\"k{i}\",\"group\":\"g\",\"percent\":{i}}}"));
        Assert.Equal(8, UsageParsers.ParseClaude("{\"limits\":[" + many + "]}").Count);
    }

    [Fact] public void Claude_spend_is_a_limit_only_when_switched_on()
    {
        Assert.DoesNotContain(UsageParsers.ParseClaude(ClaudeLimits), x => x.Id == "spend");
        var on = UsageParsers.ParseClaude("""{"five_hour":{"utilization":1},"spend":{"used":{"amount_minor":1240,"currency":"USD","exponent":2},"limit":{"amount_minor":5000,"currency":"USD","exponent":2},"percent":24.8,"enabled":true}}""");
        var spend = on.Last(); Assert.Equal("spend", spend.Id); Assert.Equal("Extra", spend.Label); Assert.Equal(24.8, spend.Used, 3); Assert.Equal("$12.40 of $50.00", spend.Detail);
        var noLimit = UsageParsers.ParseClaude("""{"spend":{"used":{"amount_minor":300,"currency":"EUR","exponent":2},"limit":null,"percent":0,"enabled":true}}""");
        Assert.Null(Assert.Single(noLimit).Detail);
        var legacy = UsageParsers.ParseClaude("""{"extra_usage":{"is_enabled":true,"utilization":61}}""");
        Assert.Equal(("spend", 61.0), (legacy[0].Id, legacy[0].Used));
        Assert.Empty(UsageParsers.ParseClaude("""{"spend":{"enabled":true,"percent":null},"extra_usage":{"is_enabled":true,"utilization":null}}"""));
    }

    [Theory]
    [InlineData("[]")] [InlineData("\"text\"")] [InlineData("42")] [InlineData("null")] [InlineData("{}")]
    [InlineData("{\"limits\":{\"a\":1},\"five_hour\":7,\"seven_day\":[1,2],\"spend\":true}")]
    public void Odd_roots_and_wrong_types_give_no_limits_and_do_not_throw(string json)
    {
        Assert.Empty(UsageParsers.ParseClaude(json)); Assert.Empty(UsageParsers.ParseCodex(json));
    }

    [Fact] public void Codex_live_shape_gives_one_weekly_limit_and_ignores_the_rest()
    {
        var w = UsageParsers.ParseCodex("""{"plan_type":"pro","rate_limit":{"allowed":true,"primary_window":{"used_percent":20,"limit_window_seconds":604800,"reset_after_seconds":348814,"reset_at":1794924497},"secondary_window":null},"code_review_rate_limit":null,"additional_rate_limits":null,"credits":{"has_credits":false,"balance":"0"}}""");
        var only = Assert.Single(w); Assert.Equal(("weekly", "Week", 80.0), (only.Id, only.Label, only.Remaining));
    }

    [Fact] public void Codex_two_windows_and_a_review_limit_get_distinct_keys_in_order()
    {
        var w = UsageParsers.ParseCodex("""
        {"rate_limit":{"primary_window":{"used_percent":5,"limit_window_seconds":604800,"reset_at":1794924497},"secondary_window":{"used_percent":40,"limit_window_seconds":18000,"reset_at":1794000000}},
         "code_review_rate_limit":{"primary_window":{"used_percent":70,"limit_window_seconds":604800,"reset_at":"soon"}}}
        """);
        Assert.Equal(["session", "weekly", "review:weekly"], w.Select(x => x.Id));
        Assert.Equal(["5h", "Week", "Review"], w.Select(x => x.Label));
        Assert.Null(w[2].ResetsAt);                                           // a reset time of the wrong type is skipped, the limit is kept
    }

    [Fact] public void Limits_saved_before_keys_existed_get_their_key_from_the_label()
    {
        var file = Path.Combine(Path.GetTempPath(), "ub-cache-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, """[{"Id":"claude","Name":"Claude","Windows":[{"Label":"5h","UsedPercent":27,"ResetsAt":"2026-11-13T16:00:00+00:00","Approx":false},{"Label":"Week","UsedPercent":48,"ResetsAt":null,"Approx":false}],"Status":"Ok","FetchedAt":"2026-11-13T10:00:00+00:00","Message":""}]""");
        try
        {
            var old = Assert.Single(UsageCache.Load(file));
            Assert.Equal(["session", "weekly"], old.Windows.Select(x => x.Id)); Assert.Null(old.Windows[0].Detail);
            UsageCache.Save(file, [old with { Windows = [new UsageWindow("Fable", 27, null, false, "weekly:fable", "note")] }]);
            var back = Assert.Single(Assert.Single(UsageCache.Load(file)).Windows);
            Assert.Equal(("weekly:fable", "Fable", "note"), (back.Id, back.Label, back.Detail));
        }
        finally { File.Delete(file); }
    }

    [Fact] public void A_reset_limit_keeps_its_key() =>
        Assert.Equal("weekly:Fable", new UsageWindow("Fable", 50, DateTimeOffset.UnixEpoch, false, "weekly:Fable").AsOf(DateTimeOffset.UtcNow).Id);
}
