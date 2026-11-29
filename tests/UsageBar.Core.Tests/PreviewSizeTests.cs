using Xunit;

namespace UsageBar.Core.Tests;

/// The preview in the settings window grows on a screen that has the room, so the bar in it is large enough to drag things on.
public class PreviewSizeTests
{
    [Fact]
    public void The_preview_keeps_its_small_size_where_the_window_would_not_fit_and_grows_where_it_does()
    {
        const float tallest = 748;                                                           // the Look tab with two providers' ring rows
        Assert.Equal(PanelLayout.PreviewH, PanelLayout.PreviewFor(700, tallest));            // a screen lower than the window: no smaller than before
        Assert.Equal(PanelLayout.PreviewH, PanelLayout.PreviewFor(tallest + PanelLayout.PreviewSpare, tallest));
        Assert.Equal(PanelLayout.PreviewH + 37.6f, PanelLayout.PreviewFor(825.6f, tallest), 2);   // 1080p at 125%: what is left over, less the spare
        Assert.Equal(PanelLayout.PreviewMax, PanelLayout.PreviewFor(1104, tallest));         // 1440p at 125%: as large as it gets
        Assert.Equal(PanelLayout.PreviewMax, PanelLayout.PreviewFor(4000, tallest));
        Assert.True(PanelLayout.PreviewMax >= 1.5f * PanelLayout.PreviewH, "the large preview is clearly larger");
    }

    [Fact]
    public void A_taller_preview_moves_everything_under_it_down_by_the_same_amount_and_changes_nothing_else()
    {
        foreach (var tab in new[] { 0, 1 })
            foreach (var side in new[] { Side.Right, Side.Left, Side.Top, Side.Bottom })
            {
                var off = new[] { new PanelProvider("codex", "Codex", false, []) };
                var small = PanelLayout.Build(off, null, side, tab); var large = PanelLayout.Build(off, null, side, tab, null, 380);
                const float more = 380 - PanelLayout.PreviewH;
                Assert.Equal(small.Height + more, large.Height, 3);
                Assert.Equal(small.Controls.Select(c => c.Id), large.Controls.Select(c => c.Id));
                var box = large.Controls.First(c => c.Id == "preview").Bounds; var was = small.Controls.First(c => c.Id == "preview").Bounds;
                Assert.Equal((was.X, was.Y, was.W, 380f), (box.X, box.Y, box.W, box.H));
                foreach (var (a, b) in small.Controls.Zip(large.Controls))
                {
                    if (a.Id == "preview") continue;
                    // above the preview nothing moves; the "+ Name" pill keeps its corner of the box; the rest moves down
                    var moved = a.Kind == ControlKind.Add ? (side == Side.Bottom ? 0 : more) : a.Bounds.Y < was.Y ? 0 : more;
                    Assert.Equal(a.Bounds.Y + moved, b.Bounds.Y, 3); Assert.Equal((a.Bounds.X, a.Bounds.W, a.Bounds.H), (b.Bounds.X, b.Bounds.W, b.Bounds.H));
                    Assert.Equal(a.Track.Y + (a.Track.H > 0 ? moved : 0), b.Track.Y, 3);
                }
                var pill = large.Controls.First(c => c.Kind == ControlKind.Add).Bounds;
                Assert.True(pill.Y >= box.Y && pill.Bottom <= box.Bottom, "the pill stays inside the preview");
            }
    }

    [Fact]
    public void Both_tabs_with_the_large_preview_fit_a_1440p_screen_at_125_percent_with_the_colour_row_open()
    {
        var two = new[] { new PanelProvider("claude", "Claude", true, [("session", "5h"), ("weekly", "Week"), ("weekly:fable", "Fable")]),
                          new PanelProvider("codex", "Codex", true, [("session", "5h"), ("weekly", "Week")]) };
        var tallest = Math.Max(PanelLayout.Build(two, null, Side.Right, 0).Height, PanelLayout.Build(two, null, Side.Right, 1).Height);
        var h = PanelLayout.PreviewFor(1104, tallest);
        Assert.True(PanelLayout.Build(two, "color:claude:weekly", Side.Right, 0, null, h).Height <= 1104);
    }
}
